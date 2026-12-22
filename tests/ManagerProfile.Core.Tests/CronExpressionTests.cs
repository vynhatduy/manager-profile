using ManagerProfile.Core.Automation;

namespace ManagerProfile.Core.Tests;

public sealed class CronExpressionTests
{
    [Theory]
    [InlineData("* * * * *", "2026-12-22T10:15:00Z", true)]
    [InlineData("*/15 * * * *", "2026-12-22T10:30:00Z", true)]
    [InlineData("*/15 * * * *", "2026-12-22T10:31:00Z", false)]
    [InlineData("0 9-17 * * 1-5", "2026-12-22T09:00:00Z", true)]  // Tuesday
    [InlineData("0 9-17 * * 1-5", "2026-12-26T09:00:00Z", false)] // Saturday
    [InlineData("5,20,45 8,20 * 12 *", "2026-12-22T20:20:00Z", true)]
    [InlineData("0 0 * * 7", "2026-12-27T00:00:00Z", true)]       // Sunday as 7
    [InlineData("0 0 * * 0", "2026-12-27T00:00:00Z", true)]       // Sunday as 0
    [InlineData("0 12 25 * 1", "2026-12-25T12:00:00Z", true)]     // DOM matches (Friday)
    [InlineData("0 12 25 * 1", "2026-12-21T12:00:00Z", true)]     // DOW matches (Monday)
    [InlineData("0 12 25 * 1", "2026-12-22T12:00:00Z", false)]    // Neither DOM nor DOW
    [InlineData("10-40/10 * * * *", "2026-12-22T10:30:00Z", true)]
    [InlineData("10-40/10 * * * *", "2026-12-22T10:35:00Z", false)]
    public void Matches_EvaluatesStandardFiveFieldExpressions(string expr, string isoUtc, bool expected)
    {
        var cron = CronExpression.Parse(expr);
        var timestamp = DateTimeOffset.Parse(isoUtc);
        Assert.Equal(expected, cron.Matches(timestamp));
    }

    [Fact]
    public void GetNextOccurrence_ReturnsExpectedNextUtcMinute()
    {
        var cron = CronExpression.Parse("30 9 * * *");
        var after = new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);
        var next = cron.GetNextOccurrence(after);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 9, 30, 0, TimeSpan.Zero), next);
    }

    [Theory]
    [InlineData("")]
    [InlineData("* * * *")]
    [InlineData("* * * * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    [InlineData("*/0 * * * *")]
    [InlineData("10-5 * * * *")]
    [InlineData("abc * * * *")]
    public void TryParse_RejectsInvalidExpressions(string expr)
    {
        Assert.False(CronExpression.TryParse(expr, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
