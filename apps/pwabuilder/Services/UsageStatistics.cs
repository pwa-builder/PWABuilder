using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Azure.Cosmos;
using Microsoft.PWABuilder.Common;

namespace PWABuilder.Services;

/// <summary>Read-only aggregates; individual browser records never leave the service.</summary>
public interface IUsageStatistics
{
    /// <summary>Gets exact distinct-browser counts and collection coverage for the five supported windows.</summary>
    Task<UsageStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default);
}

/// <summary>An inclusive UTC start date and exclusive UTC end date.</summary>
/// <param name="Id">Stable selector value.</param>
/// <param name="StartDay">First included UTC date.</param>
/// <param name="EndDay">First excluded UTC date.</param>
/// <param name="Counts">Distinct browsers by metric; null means collection has not started.</param>
public sealed record UsagePeriod(string Id, string StartDay, string EndDay, IReadOnlyDictionary<string, long?> Counts)
{
    /// <summary>Uses day boundaries rather than the local timezone or fixed-length approximations to years.</summary>
    public static IReadOnlyList<UsagePeriod> Create(DateTimeOffset now)
    {
        var end = now.UtcDateTime.Date.AddDays(1);
        return new[]
        {
            ("day", end.AddDays(-1)), ("week", end.AddDays(-7)), ("month", end.AddDays(-30)),
            ("12months", end.AddMonths(-12)), ("24months", end.AddMonths(-24))
        }.Select(window => new UsagePeriod(window.Item1, window.Item2.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), new Dictionary<string, long?>())).ToArray();
    }
}

/// <summary>Aggregate snapshot and independently tracked collection start for every producer.</summary>
/// <param name="GeneratedAt">Snapshot time.</param>
/// <param name="CollectionStarted">First collected UTC day for each metric, or null if not started.</param>
/// <param name="Periods">Five current rolling UTC windows.</param>
public sealed record UsageStatistics(DateTimeOffset GeneratedAt, IReadOnlyDictionary<string, string?> CollectionStarted,
    IReadOnlyList<UsagePeriod> Periods);

/// <summary>Local development implementation with the same monotonic deduplication semantics as Cosmos.</summary>
public sealed class InMemoryUsageAnalytics(TimeProvider clock) : IUsageAnalytics, IUsageStatistics
{
    private readonly ConcurrentDictionary<string, UsageDocument> activity = new();
    private readonly ConcurrentDictionary<string, string> coverage = new();

    /// <inheritdoc/>
    public Task RecordAsync(string? visitorId, string metric)
    {
        if (UsageMetrics.IsVisitor(visitorId) && UsageMetrics.All.Contains(metric))
        {
            var day = clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            coverage.TryAdd(metric, day);
            var id = UsageMetrics.DocumentId(visitorId!, metric);
            var document = new UsageDocument { Id = id, Type = "usage", Metric = metric, LastDay = day };
            activity.AddOrUpdate(id, document, (_, previous) =>
                string.CompareOrdinal(previous.LastDay, day) < 0 ? document : previous);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<UsageStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        var started = UsageMetrics.All.ToDictionary(metric => metric, metric => coverage.GetValueOrDefault(metric));
        var snapshot = activity.Values.ToArray();
        var periods = UsagePeriod.Create(now).Select(period => period with
        {
            Counts = UsageMetrics.All.ToDictionary(metric => metric, metric => started[metric] is null ? (long?)null
                : snapshot.LongCount(item => item.Metric == metric && string.CompareOrdinal(item.LastDay, period.StartDay) >= 0
                    && string.CompareOrdinal(item.LastDay, period.EndDay) < 0))
        }).ToArray();
        return Task.FromResult(new UsageStatistics(now, started, periods));
    }
}

/// <summary>Counts latest activity records, never sums daily distinct totals or loads browser identities.</summary>
public sealed class CosmosUsageStatistics(CosmosUsageAnalytics usage, TimeProvider clock) : IUsageStatistics
{
    /// <inheritdoc/>
    public async Task<UsageStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var coverage = await QueryAsync<UsageDocument>(new QueryDefinition(
            "SELECT c.metric, c.lastDay FROM c WHERE c.type = 'coverage'"), cancellationToken);
        var started = UsageMetrics.All.ToDictionary(metric => metric,
            metric => coverage.FirstOrDefault(document => document.Metric == metric)?.LastDay);
        var periods = new List<UsagePeriod>();
        foreach (var period in UsagePeriod.Create(now))
        {
            var query = new QueryDefinition("""
                SELECT c.metric, COUNT(1) AS users FROM c
                WHERE c.type = 'usage' AND c.lastDay >= @start AND c.lastDay < @end
                GROUP BY c.metric
                """).WithParameter("@start", period.StartDay).WithParameter("@end", period.EndDay);
            var counts = await QueryAsync<MetricCount>(query, cancellationToken);
            periods.Add(period with
            {
                Counts = UsageMetrics.All.ToDictionary(metric => metric, metric => started[metric] is null ? (long?)null
                    : counts.FirstOrDefault(count => count.Metric == metric)?.Users ?? 0)
            });
        }
        return new UsageStatistics(now, started, periods);
    }

    /// <summary>Drains aggregate query pages; a partial result is never presented as a complete count.</summary>
    private async Task<List<T>> QueryAsync<T>(QueryDefinition query, CancellationToken cancellationToken)
    {
        using var iterator = usage.Container.GetItemQueryIterator<T>(query,
            requestOptions: new QueryRequestOptions { MaxConcurrency = 1, MaxItemCount = 100 });
        var results = new List<T>();
        while (iterator.HasMoreResults)
        {
            results.AddRange(await iterator.ReadNextAsync(cancellationToken));
        }
        return results;
    }

    /// <summary>Cosmos aggregate projection containing no browser identity.</summary>
    private sealed class MetricCount
    {
        /// <summary>Metric name.</summary>
        public string Metric { get; set; } = "";
        /// <summary>Distinct active browsers.</summary>
        public long Users { get; set; }
    }
}
