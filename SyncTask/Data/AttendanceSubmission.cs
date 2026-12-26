using SQLite;

namespace SyncTask.Data;

public class AttendanceSubmission
{
    [PrimaryKey]
    public string Month { get; set; } = string.Empty;
    public bool Submitted { get; set; }
    public DateTime? LastNotificationUtc { get; set; }
    public DateTime? MailSentUtc { get; set; }
    public DateTime? MailAttemptUtc { get; set; }
    public string? MailError { get; set; }
}
