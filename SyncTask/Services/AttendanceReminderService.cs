using System.Globalization;
using System.Net.Mail;
using SQLite;
using SyncTask.Data;

namespace SyncTask.Services;

public class AttendanceReminderService
{
    private const string StartMonthKey = "attendance.reminder.startMonth";
    private const string EmailKey = "attendance.reminder.email";
    private const string PasswordKey = "attendance.reminder.gmailPassword";
    private readonly SQLiteAsyncConnection database;
    private readonly IGmailReminderSender sender;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Task initialization;

    public AttendanceReminderService(IGmailReminderSender sender)
        : this(sender, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Oka", "SyncTask"))
    {
    }

    internal AttendanceReminderService(IGmailReminderSender sender, string directory)
    {
        this.sender = sender;
        Directory.CreateDirectory(directory);
        database = new SQLiteAsyncConnection(Path.Combine(directory, "attendance_reminders.db3"));
        initialization = database.CreateTableAsync<AttendanceSubmission>();
    }

    public string Email => Preferences.Default.Get(EmailKey, string.Empty);

    public async Task SaveEmailAsync(string email, string password)
    {
        var address = new MailAddress(email.Trim());
        if (!string.Equals(address.Address, email.Trim(), StringComparison.OrdinalIgnoreCase)
            || !address.Host.Equals("gmail.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Gmailのメールアドレスを入力してください。");
        }

        if (!string.IsNullOrWhiteSpace(password))
        {
            await SecureStorage.Default.SetAsync(PasswordKey, password.Replace(" ", ""));
        }
        else if (!string.Equals(Email, address.Address, StringComparison.OrdinalIgnoreCase)
                 || await SecureStorage.Default.GetAsync(PasswordKey) is null)
        {
            throw new ArgumentException("Gmailのアプリパスワードを入力してください。");
        }

        Preferences.Default.Set(EmailKey, address.Address);
    }

    public async Task<AttendanceSubmission?> GetAsync(DateTime month)
    {
        await initialization;
        return await database.FindAsync<AttendanceSubmission>(MonthKey(month));
    }

    public async Task SetSubmittedAsync(DateTime month, bool submitted)
    {
        await gate.WaitAsync();
        try
        {
            await initialization;
            var key = MonthKey(month);
            await database.ExecuteAsync("INSERT OR IGNORE INTO AttendanceSubmission (Month, Submitted) VALUES (?, 0)", key);
            await database.ExecuteAsync("UPDATE AttendanceSubmission SET Submitted = ? WHERE Month = ?", submitted, key);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<List<AttendanceSubmission>> GetPendingAsync(DateTime today)
    {
        await gate.WaitAsync();
        try
        {
            await initialization;
            var current = new DateTime(today.Year, today.Month, 1);
            var initial = Preferences.Default.Get(StartMonthKey, string.Empty);
            DateTime first;
            if (string.IsNullOrEmpty(initial))
            {
                first = current;
                Preferences.Default.Set(StartMonthKey, MonthKey(first));
            }
            else if (!DateTime.TryParseExact(initial, "yyyy-MM", CultureInfo.InvariantCulture,
                         DateTimeStyles.None, out first))
            {
                throw new InvalidOperationException("出勤簿通知の開始月が不正です。");
            }

            var last = today.Day >= 21 ? current : current.AddMonths(-1);
            for (var month = first; month <= last; month = month.AddMonths(1))
            {
                await database.ExecuteAsync("INSERT OR IGNORE INTO AttendanceSubmission (Month, Submitted) VALUES (?, 0)", MonthKey(month));
            }

            var all = await database.Table<AttendanceSubmission>().Where(x => !x.Submitted).ToListAsync();
            return all.Where(x => string.CompareOrdinal(x.Month, MonthKey(last)) <= 0)
                .OrderBy(x => x.Month).ToList();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> ClaimNotificationAsync(string month, DateTime utcNow, bool login)
    {
        await initialization;
        var cutoff = utcNow.AddHours(-1).Ticks;
        var rows = login
            ? await database.ExecuteAsync("UPDATE AttendanceSubmission SET LastNotificationUtc = ? WHERE Month = ? AND Submitted = 0", utcNow, month)
            : await database.ExecuteAsync("UPDATE AttendanceSubmission SET LastNotificationUtc = ? WHERE Month = ? AND Submitted = 0 AND (LastNotificationUtc IS NULL OR LastNotificationUtc <= ?)", utcNow, month, cutoff);
        return rows > 0;
    }

    public async Task SendReminderEmailAsync(string month, DateTime utcNow)
    {
        await initialization;
        if (string.IsNullOrWhiteSpace(Email))
        {
            throw new InvalidOperationException("Gmailのメールアドレスを設定してください。");
        }

        var password = await SecureStorage.Default.GetAsync(PasswordKey);
        if (string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException("Gmailのアプリパスワードを設定してください。");
        }

        // Claim the attempt before sending so concurrent app instances cannot both send.
        var claimed = await database.ExecuteAsync(
            "UPDATE AttendanceSubmission SET MailAttemptUtc = ?, MailError = ? WHERE Month = ? AND Submitted = 0 AND MailSentUtc IS NULL AND (MailAttemptUtc IS NULL OR (MailError IS NOT NULL AND MailAttemptUtc <= ?))",
            utcNow, null, month, utcNow.AddHours(-1).Ticks);
        if (claimed == 0)
        {
            return;
        }

        try
        {
            await sender.SendAsync(Email, password, month);
            await database.ExecuteAsync("UPDATE AttendanceSubmission SET MailSentUtc = ?, MailError = NULL WHERE Month = ?", DateTime.UtcNow, month);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException or OperationCanceledException)
        {
            await database.ExecuteAsync("UPDATE AttendanceSubmission SET MailError = ? WHERE Month = ?",
                "メールを送信できませんでした。Gmailの設定と通信状態を確認してください。", month);
            throw new InvalidOperationException("メールを送信できませんでした。Gmailの設定と通信状態を確認してください。", ex);
        }
    }

    public async Task AllowMailRetryAsync(DateTime month)
    {
        await initialization;
        var changed = await database.ExecuteAsync(
            "UPDATE AttendanceSubmission SET MailAttemptUtc = NULL WHERE Month = ? AND Submitted = 0 AND MailSentUtc IS NULL AND MailError IS NULL AND MailAttemptUtc <= ?",
            MonthKey(month), DateTime.UtcNow.AddMinutes(-2).Ticks);
        if (changed == 0)
        {
            throw new InvalidOperationException("送信中か、再送が不要な状態です。しばらく待ってから確認してください。");
        }
    }

    public static bool IsMailDue(string month, DateTime today)
    {
        var target = DateTime.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture);
        return today.Date >= target.AddDays(22);
    }

    private static string MonthKey(DateTime month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
