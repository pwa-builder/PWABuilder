using Microsoft.PWABuilder.Common;
using PWABuilder.Services;
using Xunit;

namespace PWABuilder.Tests;

public sealed class UsageAnalyticsTests
{
    [Fact]
    public async Task Repeated_activity_counts_a_browser_once_per_metric_and_window()
    {
        var clock = new UsageClock(new DateTimeOffset(2026, 12, 14, 16, 0, 0, TimeSpan.Zero));
        var usage = new InMemoryUsageAnalytics(clock);
        var first = Guid.NewGuid().ToString();
        await usage.RecordAsync(first, UsageMetrics.Visit);
        await usage.RecordAsync(first, UsageMetrics.Visit);
        await usage.RecordAsync(first, UsageMetrics.Ios);
        clock.Now = clock.Now.AddDays(-6);
        await usage.RecordAsync(first, UsageMetrics.Visit);
        await usage.RecordAsync(Guid.NewGuid().ToString(), UsageMetrics.Visit);
        clock.Now = clock.Now.AddDays(6);

        var result = await usage.GetStatisticsAsync();
        Assert.Equal(1, result.Periods[0].Counts[UsageMetrics.Visit]);
        Assert.Equal(2, result.Periods[1].Counts[UsageMetrics.Visit]);
        Assert.Equal(1, result.Periods[1].Counts[UsageMetrics.Ios]);
        Assert.Null(result.Periods[0].Counts[UsageMetrics.GooglePlay]);
        Assert.NotNull(result.CollectionStarted[UsageMetrics.Visit]);
    }

    [Fact]
    public async Task Windows_include_the_first_utc_day_but_exclude_the_preceding_day()
    {
        var clock = new UsageClock(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero));
        var usage = new InMemoryUsageAnalytics(clock);
        foreach (var date in new[] { "2026-12-08", "2026-12-07", "2026-11-15", "2026-11-14", "2025-12-15", "2024-12-15", "2024-12-14" })
        {
            clock.Now = DateTimeOffset.Parse(date + "T23:59:59Z");
            await usage.RecordAsync(Guid.NewGuid().ToString(), UsageMetrics.Visit);
        }
        clock.Now = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
        var periods = (await usage.GetStatisticsAsync()).Periods;
        Assert.Equal(new long?[] { 0, 1, 3, 5, 6 }, periods.Select(period => period.Counts[UsageMetrics.Visit]));
        Assert.Equal("2024-12-15", periods[4].StartDay);
    }

    [Fact]
    public async Task Invalid_identifiers_and_unknown_metrics_never_create_usage()
    {
        var usage = new InMemoryUsageAnalytics(TimeProvider.System);
        await usage.RecordAsync("not-a-uuid", UsageMetrics.Visit);
        await usage.RecordAsync(Guid.Empty.ToString(), UsageMetrics.Visit);
        await usage.RecordAsync(" " + Guid.NewGuid().ToString() + " ", UsageMetrics.Visit);
        await usage.RecordAsync(Guid.NewGuid().ToString(), "arbitrary");
        var result = await usage.GetStatisticsAsync();
        Assert.All(result.CollectionStarted.Values, value => Assert.Null(value));
    }

    [Fact]
    public void Month_windows_use_utc_and_handle_leap_years()
    {
        var periods = UsagePeriod.Create(new DateTimeOffset(2025, 3, 1, 0, 30, 0, TimeSpan.FromHours(2)));
        Assert.Equal("2025-02-28", periods[0].StartDay);
        Assert.Equal("2024-03-01", periods[3].StartDay);
        Assert.Equal("2023-03-01", periods[4].StartDay);
    }

    private sealed class UsageClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
