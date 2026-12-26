using System.Net;
using System.Net.Mail;

namespace SyncTask.Services;

public interface IGmailReminderSender
{
    Task SendAsync(string address, string password, string month);
}

public sealed class GmailReminderSender : IGmailReminderSender
{
    public async Task SendAsync(string address, string password, string month)
    {
        using var message = new MailMessage(address, address)
        {
            Subject = $"【出勤簿】{month} の提出を確認してください",
            Body = $"{month} の出勤簿が未提出です。提出後、SyncTaskで提出済みにしてください。"
        };
        using var client = new SmtpClient("smtp.gmail.com", 587)
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(address, password),
            Timeout = 30000
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await client.SendMailAsync(message, timeout.Token);
    }
}
