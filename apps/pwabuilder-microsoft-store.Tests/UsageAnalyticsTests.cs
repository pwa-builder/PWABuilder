using System.Net;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.PWABuilder.Common;
using Moq;
using PWABuilder.MicrosoftStore.Models;
using Xunit;

namespace PWABuilder.MicrosoftStore.Tests;

public sealed class UsageAnalyticsTests
{
    [Fact]
    public async Task Duplicate_activity_emits_a_monotonic_patch_without_payload_or_identity_fields()
    {
        var container = new Mock<Container>();
        container.Setup(value => value.CreateItemAsync(It.IsAny<UsageDocument>(), It.IsAny<PartitionKey?>(),
            It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("exists", HttpStatusCode.Conflict, 0, "", 0));
        string? actualId = null;
        PatchItemRequestOptions? actualOptions = null;
        IReadOnlyList<PatchOperation>? actualPatches = null;
        container.Setup(value => value.PatchItemAsync<UsageDocument>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
            It.IsAny<IReadOnlyList<PatchOperation>>(), It.IsAny<PatchItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback<string, PartitionKey, IReadOnlyList<PatchOperation>, PatchItemRequestOptions, CancellationToken>(
                (id, partition, patches, options, _) =>
                {
                    actualId = id;
                    actualOptions = options;
                    actualPatches = patches;
                    Assert.Equal(new PartitionKey(id), partition);
                })
            .ThrowsAsync(new CosmosException("already newer", HttpStatusCode.PreconditionFailed, 0, "", 0));
        using var store = new CosmosUsageAnalytics(container.Object, NullLogger.Instance, new FixedClock());

        await store.RecordAsync("550E8400-E29B-41D4-A716-446655440000", UsageMetrics.GooglePlay);

        Assert.Equal("googlePlay:a3a9e1ed9732cab28868127be00f1ce921acaefdd5c3b23a6e9e0072bd9c1a34", actualId);
        Assert.Equal("FROM c WHERE c.lastDay < '2026-12-14'", actualOptions?.FilterPredicate);
        var patch = Assert.Single(actualPatches!);
        Assert.Equal("/lastDay", patch.Path);
        Assert.Equal("2026-12-14", Assert.IsAssignableFrom<PatchOperation<string>>(patch).Value);
    }

    [Fact]
    public async Task Cosmos_failure_does_not_turn_successful_generation_into_a_failure()
    {
        var container = new Mock<Container>();
        container.Setup(value => value.CreateItemAsync(It.IsAny<UsageDocument>(), It.IsAny<PartitionKey?>(),
            It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("unavailable", HttpStatusCode.ServiceUnavailable, 0, "", 0));
        using var usage = new CosmosUsageAnalytics(container.Object, NullLogger.Instance, new FixedClock());
        var settings = Options.Create(new AppSettings { ImageGeneratorApiUrl = new Uri("https://example.com") });
        var packages = new CosmosDbService(settings, NullLogger<CosmosDbService>.Instance);
        using var telemetryConfiguration = TelemetryConfiguration.CreateDefault();
        var analytics = new Analytics(settings, NullLogger<Analytics>.Instance,
            new TelemetryClient(telemetryConfiguration), packages, usage);
        await analytics.RecordStorePackageSuccess(new WindowsAppPackageOptions { Url = new Uri("https://example.com") },
            WindowsPackageType.StorePackage, new AnalyticsInfo { VisitorId = Guid.NewGuid().ToString() });
    }

    [Fact]
    public async Task Only_store_submission_success_records_a_store_packager()
    {
        var usage = new RecordingUsage();
        var settings = Options.Create(new AppSettings { ImageGeneratorApiUrl = new Uri("https://example.com") });
        using var telemetryConfiguration = TelemetryConfiguration.CreateDefault();
        var analytics = new Analytics(settings, NullLogger<Analytics>.Instance, new TelemetryClient(telemetryConfiguration),
            new CosmosDbService(settings, NullLogger<CosmosDbService>.Instance), usage);
        var options = new WindowsAppPackageOptions { Url = new Uri("https://example.com") };
        var info = new AnalyticsInfo { VisitorId = Guid.NewGuid().ToString() };
        await analytics.RecordStorePackageSuccess(options, WindowsPackageType.DeveloperPackage, info);
        await analytics.RecordStorePackageFailure(new Exception("build failed"), options, WindowsPackageType.StorePackage, info);
        Assert.Empty(usage.Events);
        await analytics.RecordStorePackageSuccess(options, WindowsPackageType.StorePackage, info);
        Assert.Equal((info.VisitorId, "microsoftStore"), Assert.Single(usage.Events));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-14T12:00:00Z");
    }

    private sealed class RecordingUsage : IUsageAnalytics
    {
        public List<(string?, string)> Events { get; } = [];
        public Task RecordAsync(string? visitorId, string metric)
        {
            Events.Add((visitorId, metric));
            return Task.CompletedTask;
        }
    }
}
