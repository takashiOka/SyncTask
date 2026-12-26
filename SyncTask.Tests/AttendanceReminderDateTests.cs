using SyncTask.Services;
using Xunit;

namespace SyncTask.Tests;

public sealed class AttendanceReminderDateTests
{
    [Theory]
    [InlineData(2026, 12, 21, false)]
    [InlineData(2026, 12, 22, false)]
    [InlineData(2026, 12, 23, true)]
    [InlineData(2027, 1, 1, true)]
    public void EmailStartsOnTwentyThird(int year, int month, int day, bool due)
    {
        Assert.Equal(due, AttendanceReminderService.IsMailDue("2026-12", new DateTime(year, month, day)));
    }
}
