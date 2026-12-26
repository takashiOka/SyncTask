using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace SyncTask.Services;

public sealed class AttendanceReminderHost
{
    private readonly AttendanceReminderService reminders;
    private readonly ILogger<AttendanceReminderHost> logger;
    private readonly CancellationTokenSource cancellation = new();
    private Microsoft.UI.Xaml.Window? window;
    private AppWindow? appWindow;
    private System.Windows.Forms.NotifyIcon? tray;
    private bool exiting;

    public AttendanceReminderHost(AttendanceReminderService reminders, ILogger<AttendanceReminderHost> logger)
    {
        this.reminders = reminders;
        this.logger = logger;
    }

    public string? LastError { get; private set; }
    public event Action? Changed;
    public event Action? OpenAttendanceRequested;

    public async Task StartAsync(Microsoft.UI.Xaml.Window nativeWindow)
    {
        if (window is not null)
        {
            return;
        }

        var instance = Microsoft.Windows.AppLifecycle.AppInstance.FindOrRegisterForKey("SyncTask");
        if (!instance.IsCurrent)
        {
            await instance.RedirectActivationToAsync(Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs());
            nativeWindow.Close();
            return;
        }

        window = nativeWindow;
        instance.Activated += (_, _) => OpenWindow(false);
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
        appWindow = AppWindow.GetFromWindowId(id);
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("SyncTaskを開く", null, (_, _) => OpenWindow(false));
        menu.Items.Add("終了", null, (_, _) => Exit());
        tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "SyncTask",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => OpenWindow(false);
        appWindow.Closing += OnClosing;
        _ = RunAsync(cancellation.Token);
    }

    private async Task RunAsync(CancellationToken token)
    {
        var login = true;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try
                {
                    var now = DateTime.Now;
                    var pending = await reminders.GetPendingAsync(now);
                    var errors = new List<string>();
                    foreach (var item in pending)
                    {
                        try
                        {
                            if (await reminders.ClaimNotificationAsync(item.Month, DateTime.UtcNow, login))
                            {
                                ShowToast("出勤簿の提出を確認してください", $"{item.Month} の出勤簿が未提出です。");
                            }
                        }
                        catch (Exception ex)
                        {
                            logger.LogError(ex, "出勤簿通知の表示に失敗しました。");
                            errors.Add("Windows通知を表示できませんでした。");
                        }

                        if (item.MailSentUtc is null && AttendanceReminderService.IsMailDue(item.Month, now))
                        {
                            try
                            {
                                await reminders.SendReminderEmailAsync(item.Month, DateTime.UtcNow);
                                var latest = await reminders.GetAsync(DateTime.ParseExact(item.Month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture));
                                if (latest?.MailError is not null)
                                {
                                    errors.Add($"{item.Month} のメールを送信できませんでした。設定と通信状態を確認してください。");
                                }
                                else if (latest?.MailAttemptUtc is not null && latest.MailSentUtc is null)
                                {
                                    errors.Add($"{item.Month} のメールの送信結果が不明です。出勤簿画面で確認してください。");
                                }
                            }
                            catch (Exception)
                            {
                                logger.LogError("出勤簿メールの送信に失敗しました。");
                                errors.Add($"{item.Month} のメールを送信できませんでした。Gmailの設定と通信状態を確認してください。");
                            }
                        }
                    }

                    LastError = errors.Count == 0 ? null : string.Join(" ", errors.Distinct());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "出勤簿リマインダーの処理に失敗しました。");
                    LastError = "出勤簿リマインダーの処理に失敗しました。設定と通信状態を確認してください。";
                }
                Changed?.Invoke();
                login = false;
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private void ShowToast(string title, string body)
    {
        var document = new XmlDocument();
        var escapedTitle = System.Security.SecurityElement.Escape(title);
        var escapedBody = System.Security.SecurityElement.Escape(body);
        document.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>{escapedTitle}</text><text>{escapedBody}</text></binding></visual></toast>");
        var toast = new ToastNotification(document);
        toast.Activated += (_, _) => OpenWindow(true);
        ToastNotificationManager.CreateToastNotifier().Show(toast);
    }

    private void OpenWindow(bool attendance)
    {
        window?.DispatcherQueue.TryEnqueue(() =>
        {
            appWindow?.Show();
            window.Activate();
            if (attendance)
            {
                OpenAttendanceRequested?.Invoke();
            }
        });
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!exiting)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    private void Exit()
    {
        window?.DispatcherQueue.TryEnqueue(() =>
        {
            exiting = true;
            cancellation.Cancel();
            tray?.Dispose();
            window.Close();
        });
    }
}
