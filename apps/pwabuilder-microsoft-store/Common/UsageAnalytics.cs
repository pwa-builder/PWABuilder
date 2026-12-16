using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure.Identity;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;

namespace Microsoft.PWABuilder.Common;

/// <summary>Allowlisted usage metrics shared by the packaging services.</summary>
public static class UsageMetrics
{
    /// <summary>First-party browser identity, separate from correlation and owner credentials.</summary>
    public const string VisitorHeader = "x-pwabuilder-visitor-id";
    /// <summary>A visit to the public application.</summary>
    public const string Visit = "visit";
    /// <summary>A successfully generated iOS package.</summary>
    public const string Ios = "ios";
    /// <summary>A successfully generated Google Play package.</summary>
    public const string GooglePlay = "googlePlay";
    /// <summary>A successfully generated Microsoft Store submission package.</summary>
    public const string MicrosoftStore = "microsoftStore";
    /// <summary>All supported metric names.</summary>
    public static IReadOnlyList<string> All { get; } = [Visit, Ios, GooglePlay, MicrosoftStore];

    /// <summary>Accepts only nonempty canonical UUIDs, never arbitrary header data.</summary>
    public static bool IsVisitor(string? value) =>
        value is { Length: 36 } && Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty;

    /// <summary>Derives a metric-specific opaque identity with the same format in every producer.</summary>
    public static string DocumentId(string visitorId, string metric) =>
        metric + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Guid.Parse(visitorId).ToString("D")))).ToLowerInvariant();
}

/// <summary>Best-effort usage recording; failures must never fail package generation.</summary>
public interface IUsageAnalytics
{
    /// <summary>Records a validated browser's activity using the server's UTC day.</summary>
    Task RecordAsync(string? visitorId, string metric);
}

/// <summary>Shared Cosmos contract and monotonic writer, also linked into the PWABuilder web service.</summary>
public sealed class CosmosUsageAnalytics : IUsageAnalytics, IDisposable
{
    private CosmosClient? client;
    private readonly Lazy<Container> container;
    private readonly ILogger logger;
    private readonly TimeProvider clock;
    private readonly ConcurrentDictionary<string, bool> coverageReady = new();
    /// <summary>The preprovisioned, dedicated usage container partitioned by /id.</summary>
    public Container Container => container.Value;

    /// <summary>Uses managed identity in Azure, with an explicit optional emulator connection locally.</summary>
    public CosmosUsageAnalytics(string endpoint, string database, string container, string managedIdentity,
        string localConnectionString, ILogger logger, TimeProvider clock)
    {
        this.logger = logger;
        this.clock = clock;
        this.container = new Lazy<Container>(() =>
        {
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(container))
            {
                throw new InvalidOperationException("Configure the Cosmos usage endpoint, database, and container.");
            }
            var options = new CosmosClientOptions
            {
                SerializerOptions = new CosmosSerializationOptions { PropertyNamingPolicy = CosmosPropertyNamingPolicy.CamelCase }
            };
            var local = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback;
            client = local && !string.IsNullOrWhiteSpace(localConnectionString)
                ? new CosmosClient(localConnectionString, options)
                : new CosmosClient(endpoint, string.IsNullOrWhiteSpace(managedIdentity)
                    ? new ManagedIdentityCredential() : new ManagedIdentityCredential(managedIdentity), options);
            return client.GetContainer(database, container);
        });
    }

    /// <summary>Uses an externally managed container without taking ownership of its client.</summary>
    public CosmosUsageAnalytics(Container container, ILogger logger, TimeProvider clock)
    {
        this.container = new Lazy<Container>(() => container);
        this.logger = logger;
        this.clock = clock;
    }

    /// <inheritdoc/>
    public async Task RecordAsync(string? visitorId, string metric)
    {
        if (string.IsNullOrEmpty(visitorId))
        {
            return; // Storage can be unavailable or the caller may not be the website.
        }
        if (!UsageMetrics.IsVisitor(visitorId) || !UsageMetrics.All.Contains(metric))
        {
            logger.LogWarning("Rejected invalid usage analytics identity or metric.");
            return;
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var day = clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!coverageReady.ContainsKey(metric))
            {
                await CreateIfAbsentAsync(new UsageDocument
                {
                    Id = "coverage:" + metric, Type = "coverage", Metric = metric, LastDay = day, Ttl = -1
                }, timeout.Token);
                coverageReady.TryAdd(metric, true);
            }
            var document = new UsageDocument
            {
                Id = UsageMetrics.DocumentId(visitorId, metric), Type = "usage", Metric = metric, LastDay = day
            };
            if (!await CreateIfAbsentAsync(document, timeout.Token))
            {
                try
                {
                    // A delayed request must not overwrite more recent activity from another instance.
                    await Container.PatchItemAsync<UsageDocument>(document.Id, new PartitionKey(document.Id),
                        [PatchOperation.Set("/lastDay", day)],
                        new PatchItemRequestOptions
                        {
                            FilterPredicate = $"FROM c WHERE c.lastDay < '{day}'",
                            EnableContentResponseOnWrite = false
                        }, timeout.Token);
                }
                catch (CosmosException error) when (error.StatusCode is HttpStatusCode.PreconditionFailed)
                {
                    // This browser has already been counted for this day or a later one.
                }
            }
        }
        catch (Exception error)
        {
            logger.LogError("Unable to persist usage analytics for {Metric}: {ErrorType}.", metric, error.GetType().Name);
        }
    }

    /// <summary>Creates a deterministic record, treating duplicate activity as expected.</summary>
    private async Task<bool> CreateIfAbsentAsync(UsageDocument document, CancellationToken cancellationToken)
    {
        try
        {
            await Container.CreateItemAsync(document, new PartitionKey(document.Id),
                new ItemRequestOptions { EnableContentResponseOnWrite = false }, cancellationToken);
            return true;
        }
        catch (CosmosException error) when (error.StatusCode is HttpStatusCode.Conflict)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => client?.Dispose();
}

/// <summary>Minimal shared usage schema. No URL, IP, profile, correlation ID, or raw visitor ID.</summary>
public sealed class UsageDocument
{
    /// <summary>Metric-specific browser hash, or a coverage marker ID.</summary>
    public string Id { get; set; } = "";
    /// <summary>Either usage or coverage.</summary>
    public string Type { get; set; } = "";
    /// <summary>An allowlisted metric.</summary>
    public string Metric { get; set; } = "";
    /// <summary>UTC activity day, or first collection day for coverage markers.</summary>
    public string LastDay { get; set; } = "";
    /// <summary>Retains inactive browsers beyond the longest window; coverage markers never expire.</summary>
    public int Ttl { get; set; } = 800 * 24 * 60 * 60;
}
