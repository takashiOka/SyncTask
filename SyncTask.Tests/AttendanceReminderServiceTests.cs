using System.Net.Mail;
using SyncTask.Services;
using Xunit;

namespace SyncTask.Tests;

public sealed class AttendanceReminderServiceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SyncTaskTests", Guid.NewGuid().ToString("N"));
    private readonly FakeSender sender = new();
    private readonly AttendanceReminderService service;

    public AttendanceReminderServiceTests()
    {
        Preferences.Default.Clear();
        SecureStorage.Default.Clear();
        service = new AttendanceReminderService(sender, directory);
    }

    [Fact]
    public async Task TracksFromFirstUseAndKeepsUnsubmittedMonthsAcrossNewYear()
    {
        Assert.Empty(await service.GetPendingAsync(new DateTime(2026, 12, 20)));
        Assert.Equal("2026-12", Assert.Single(await service.GetPendingAsync(new DateTime(2026, 12, 21))).Month);
        Assert.Equal(new[] { "2026-12", "2027-01" },
            (await service.GetPendingAsync(new DateTime(2027, 1, 21))).Select(x => x.Month));
        await service.SetSubmittedAsync(new DateTime(2026, 12, 1), true);
        Assert.Equal("2027-01", Assert.Single(await service.GetPendingAsync(new DateTime(2027, 1, 21))).Month);
        await service.SetSubmittedAsync(new DateTime(2026, 12, 1), false);
        Assert.Equal(2, (await service.GetPendingAsync(new DateTime(2027, 1, 21))).Count);
    }

    [Fact]
    public async Task NotificationsRepeatAfterOneHourAndStopWhenSubmitted()
    {
        await service.GetPendingAsync(new DateTime(2026, 12, 21));
        var time = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(await service.ClaimNotificationAsync("2026-12", time, true));
        Assert.False(await service.ClaimNotificationAsync("2026-12", time.AddMinutes(59), false));
        Assert.True(await service.ClaimNotificationAsync("2026-12", time.AddHours(1), false));
        await service.SetSubmittedAsync(new DateTime(2026, 12, 1), true);
        Assert.False(await service.ClaimNotificationAsync("2026-12", time.AddHours(2), true));
    }

    [Fact]
    public async Task SendsOnlyOnceEvenWhenAttemptsOverlap()
    {
        await service.SaveEmailAsync("test@gmail.com", "fake password");
        await service.GetPendingAsync(new DateTime(2026, 12, 23));
        var time = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        await Task.WhenAll(service.SendReminderEmailAsync("2026-12", time), service.SendReminderEmailAsync("2026-12", time));
        await service.SendReminderEmailAsync("2026-12", time.AddHours(1));
        Assert.Equal(1, sender.Count);
        Assert.NotNull((await service.GetAsync(new DateTime(2026, 12, 1)))!.MailSentUtc);
    }

    [Fact]
    public async Task FailedEmailWaitsAnHourBeforeRetry()
    {
        await service.SaveEmailAsync("test@gmail.com", "fake password");
        await service.GetPendingAsync(new DateTime(2026, 12, 23));
        var time = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        sender.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendReminderEmailAsync("2026-12", time));
        Assert.NotNull((await service.GetAsync(new DateTime(2026, 12, 1)))!.MailError);
        sender.Fail = false;
        await service.SendReminderEmailAsync("2026-12", time.AddMinutes(59));
        Assert.Equal(1, sender.Count);
        await service.SendReminderEmailAsync("2026-12", time.AddHours(1));
        Assert.Equal(2, sender.Count);
    }

    [Fact]
    public async Task SubmittedMonthDoesNotSendEmail()
    {
        await service.SaveEmailAsync("test@gmail.com", "fake password");
        await service.GetPendingAsync(new DateTime(2026, 12, 23));
        await service.SetSubmittedAsync(new DateTime(2026, 12, 1), true);
        await service.SendReminderEmailAsync("2026-12", DateTime.UtcNow);
        Assert.Equal(0, sender.Count);
    }

    [Fact]
    public async Task InterruptedAttemptRequiresExplicitRetry()
    {
        await service.SaveEmailAsync("test@gmail.com", "fake password");
        await service.GetPendingAsync(new DateTime(2026, 12, 23));
        sender.Interrupt = true;
        var oldAttempt = DateTime.UtcNow.AddMinutes(-3);
        await Assert.ThrowsAsync<Exception>(() => service.SendReminderEmailAsync("2026-12", oldAttempt));
        sender.Interrupt = false;
        await service.SendReminderEmailAsync("2026-12", DateTime.UtcNow);
        Assert.Equal(1, sender.Count);
        await service.AllowMailRetryAsync(new DateTime(2026, 12, 1));
        await service.SendReminderEmailAsync("2026-12", DateTime.UtcNow);
        Assert.Equal(2, sender.Count);
    }

    public void Dispose()
    {
        SQLite.SQLiteAsyncConnection.ResetPool();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }

    }

    private sealed class FakeSender : IGmailReminderSender
    {
        public int Count { get; private set; }
        public bool Fail { get; set; }
        public bool Interrupt { get; set; }

        public async Task SendAsync(string address, string password, string month)
        {
            Count++;
            await Task.Delay(20);
            if (Interrupt)
            {
                throw new Exception("interrupted");
            }
            if (Fail)
            {
                throw new SmtpException("test failure");
            }
        }
    }
}
