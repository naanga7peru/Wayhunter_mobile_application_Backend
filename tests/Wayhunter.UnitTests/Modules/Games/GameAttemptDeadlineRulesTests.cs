using System;
using Wayhunter.Domain.Modules.Games.Services;
using Xunit;

namespace Wayhunter.UnitTests.Modules.Games;

public sealed class GameAttemptDeadlineRulesTests
{
    private static readonly DateTimeOffset StartedAt =
        new(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CalculateDeadline_UsesOneMonthWindow()
    {
        var deadline = GameAttemptDeadlineRules.CalculateDeadlineUtc(
            StartedAt, StartedAt.AddDays(40));

        Assert.Equal(StartedAt.AddDays(30), deadline);
    }

    [Fact]
    public void CalculateDeadline_CapsAtGameExpiry()
    {
        var expiry = StartedAt.AddDays(12);
        Assert.Equal(expiry,
            GameAttemptDeadlineRules.CalculateDeadlineUtc(StartedAt, expiry));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CalculateDeadline_RejectsExpiredGame(int secondsAfterExpiry)
    {
        Assert.Throws<InvalidOperationException>(() =>
            GameAttemptDeadlineRules.CalculateDeadlineUtc(
                StartedAt, StartedAt.AddSeconds(secondsAfterExpiry)));
    }

    [Fact]
    public void CalculateDeadline_RejectsNonUtcTimestamps()
    {
        Assert.Throws<ArgumentException>(() =>
            GameAttemptDeadlineRules.CalculateDeadlineUtc(
                StartedAt.ToOffset(TimeSpan.FromHours(5.5)),
                StartedAt.AddDays(30)));
        Assert.Throws<ArgumentException>(() =>
            GameAttemptDeadlineRules.CalculateDeadlineUtc(
                StartedAt, StartedAt.AddDays(30).ToOffset(TimeSpan.FromHours(5.5))));
    }

    [Fact]
    public void EnsureActive_AllowsBeforeDeadlineAndRejectsAtDeadline()
    {
        var deadline = StartedAt.AddDays(30);
        GameAttemptDeadlineRules.EnsureActive(
            StartedAt, deadline, deadline.AddTicks(-1));
        Assert.Throws<InvalidOperationException>(() =>
            GameAttemptDeadlineRules.EnsureActive(StartedAt, deadline, deadline));
    }
}
