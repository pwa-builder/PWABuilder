using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PuppeteerSharp;
using PWABuilder.Common;
using PWABuilder.Controllers;
using PWABuilder.Services;
using Xunit;

namespace PWABuilder.Tests;

/// <summary>Exercises manifest discovery through the public HTTP contract without external services.</summary>
public sealed class ManifestDetectionTests
{
    /// <summary>Discovery resolves relative links and returns original properties, not the sanitized analysis manifest.</summary>
    [Fact]
    public async Task Find_returns_original_manifest_object_and_absolute_url()
    {
        await using var fixture = await Fixture.CreateAsync("""
            {"name":"Original","icons":[{"src":"data:image/png;base64,AAAA"}],"custom":{"enabled":true}}
            """);
        var response = await fixture.FindAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(2, body.EnumerateObject().Count());
        Assert.Equal("https://example.com/app/manifest.json", body.GetProperty("manifestUrl").GetString());
        Assert.Equal(JsonValueKind.Object, body.GetProperty("manifest").ValueKind);
        Assert.Equal("data:image/png;base64,AAAA", body.GetProperty("manifest").GetProperty("icons")[0].GetProperty("src").GetString());
        Assert.True(body.GetProperty("manifest").GetProperty("custom").GetProperty("enabled").GetBoolean());
    }

    /// <summary>Bad input is rejected before fetching any website or launching the browser.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("http://example.com")]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://10.0.0.1")]
    [InlineData("https://localhost")]
    [InlineData("https://user:password@example.com")]
    public async Task Invalid_site_returns_bad_request(string site)
    {
        await using var fixture = await Fixture.CreateAsync("{}");
        var response = await fixture.Client.GetAsync("/api/manifests/find?site=" + Uri.EscapeDataString(site));
        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
    }

    /// <summary>A missing manifest is a detailed HTTP failure rather than a legacy error-shaped success.</summary>
    [Fact]
    public async Task Missing_manifest_returns_not_found()
    {
        await using var fixture = await Fixture.CreateAsync("{}", html: "<html></html>");
        var response = await fixture.FindAsync();
        await AssertProblemAsync(response, HttpStatusCode.NotFound);
    }

    /// <summary>Malformed JSON and non-object roots are upstream failures, not successful manifests.</summary>
    [Theory]
    [InlineData("{broken-secret-marker")]
    [InlineData("<html>secret-marker</html>")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"manifest\"")]
    public async Task Invalid_manifest_returns_bad_gateway(string manifest)
    {
        await using var fixture = await Fixture.CreateAsync(manifest);
        var response = await fixture.FindAsync();
        await AssertProblemAsync(response, HttpStatusCode.BadGateway);
        Assert.DoesNotContain("secret-marker", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Fetch errors retain the upstream status without leaking the upstream response body.</summary>
    [Fact]
    public async Task Upstream_failure_returns_safe_details()
    {
        await using var fixture = await Fixture.CreateAsync("secret-marker", manifestStatus: HttpStatusCode.Forbidden);
        var response = await fixture.FindAsync();
        await AssertProblemAsync(response, HttpStatusCode.BadGateway);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("403", body);
        Assert.DoesNotContain("secret-marker", body);
    }

    /// <summary>A truncated upstream body can still be recovered through browser discovery and fetching.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Browser_recovers_from_upstream_body_read_failure(bool htmlReadFails)
    {
        await using var fixture = await Fixture.CreateAsync("""{"name":"Recovered"}""",
            browserManifestUrl: "https://example.com/app/manifest.json", browserManifest: """{"name":"Recovered"}""",
            failHtmlRead: htmlReadFails, failManifestRead: !htmlReadFails);
        var response = await fixture.FindAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Recovered", (await ReadJsonAsync(response)).GetProperty("manifest").GetProperty("name").GetString());
    }

    /// <summary>Unrecoverable upstream stream errors are safe gateway failures, not internal server errors.</summary>
    [Fact]
    public async Task Upstream_body_read_failure_returns_bad_gateway()
    {
        await using var fixture = await Fixture.CreateAsync("{}", failManifestRead: true);
        var response = await fixture.FindAsync();

        await AssertProblemAsync(response, HttpStatusCode.BadGateway);
        Assert.DoesNotContain("secret-marker", await response.Content.ReadAsStringAsync());
    }

    /// <summary>The limit includes the response envelope and URL; exactly 2 MiB is allowed.</summary>
    [Theory]
    [InlineData(0, HttpStatusCode.OK)]
    [InlineData(1, HttpStatusCode.RequestEntityTooLarge)]
    public async Task Complete_response_size_is_limited(int extraBytes, HttpStatusCode expected)
    {
        // Include the complete ASCII envelope when constructing an exact-size response.
        const string emptyResponse = """{"manifestUrl":"https://example.com/app/manifest.json","manifest":{"name":""}}""";
        var manifest = "{\"name\":\"" + new string('a', 2_097_152 - emptyResponse.Length + extraBytes) + "\"}";
        await using var fixture = await Fixture.CreateAsync(manifest);
        var response = await fixture.FindAsync();

        Assert.Equal(expected, response.StatusCode);
        if (expected is HttpStatusCode.OK)
        {
            Assert.Equal(2_097_152, (await response.Content.ReadAsByteArrayAsync()).Length);
        }
        else
        {
            await AssertProblemAsync(response, expected);
        }
    }

    /// <summary>Unicode and JSON escaping cannot bypass the actual serialized-output size limit.</summary>
    [Theory]
    [InlineData('\u00e9')]
    [InlineData('<')]
    public async Task Escaped_output_size_is_limited(char character)
    {
        await using var fixture = await Fixture.CreateAsync("{\"name\":\"" + new string(character, 400_000) + "\"}");
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.RequestEntityTooLarge);
    }

    /// <summary>Oversized manifests fail even when their HTTP response does not declare a content length.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oversized_fetched_or_cached_manifest_is_rejected(bool cached)
    {
        var manifest = "{\"name\":\"" + new string('a', 2_097_152) + "\"}";
        await using var fixture = await Fixture.CreateAsync(manifest, cacheManifest: cached);
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.RequestEntityTooLarge);
    }

    /// <summary>A declared oversized body is rejected before it is read.</summary>
    [Fact]
    public async Task Oversized_content_length_is_rejected()
    {
        await using var fixture = await Fixture.CreateAsync("{}", declaredManifestLength: 2_097_153);
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.RequestEntityTooLarge);
    }

    /// <summary>Browser discovery may recover after a failed direct HTML fetch.</summary>
    [Fact]
    public async Task Browser_discovery_recovers_from_html_fetch_failure()
    {
        await using var fixture = await Fixture.CreateAsync("""{"name":"Browser"}""", htmlStatus: HttpStatusCode.Forbidden,
            browserManifestUrl: "https://example.com/app/manifest.json");
        var response = await fixture.FindAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Browser", (await ReadJsonAsync(response)).GetProperty("manifest").GetProperty("name").GetString());
    }

    /// <summary>Browser-only inline manifests retain their original URL and inline image content.</summary>
    [Fact]
    public async Task Browser_inline_manifest_is_preserved()
    {
        const string manifest = """{"icons":[{"src":"data:image/png;base64,AAAA"}]}""";
        var url = "data:application/manifest+json;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(manifest));
        await using var fixture = await Fixture.CreateAsync("{}", html: "<html></html>",
            browserManifestUrl: url, browserManifest: manifest);
        var response = await fixture.FindAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(url, body.GetProperty("manifestUrl").GetString());
        Assert.Equal("data:image/png;base64,AAAA", body.GetProperty("manifest").GetProperty("icons")[0].GetProperty("src").GetString());
    }

    /// <summary>Browser content is subject to the same output limit as directly fetched content.</summary>
    [Fact]
    public async Task Oversized_browser_manifest_is_rejected()
    {
        await using var fixture = await Fixture.CreateAsync("{}", html: "<html></html>",
            browserManifestUrl: "data:application/json,{}",
            browserManifest: "{\"name\":\"" + new string('a', 2_097_152) + "\"}");
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.RequestEntityTooLarge);
    }

    /// <summary>Inline URLs count toward the full result and cannot be replaced with a placeholder.</summary>
    [Theory]
    [InlineData(1_100_000)]
    [InlineData(2_097_153)]
    public async Task Large_original_browser_url_is_subject_to_the_result_limit(int length)
    {
        var manifest = "{\"name\":\"" + new string('a', length) + "\"}";
        await using var fixture = await Fixture.CreateAsync("{}", html: "<html></html>",
            browserManifestUrl: "data:application/json," + Uri.EscapeDataString(manifest), browserManifest: manifest);
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.RequestEntityTooLarge);
    }

    /// <summary>Browser and HTTP discovery reject manifest links to private addresses and unsupported schemes.</summary>
    [Theory]
    [InlineData("http://127.0.0.1/manifest.json")]
    [InlineData("https://169.254.169.254/manifest.json")]
    [InlineData("file:///manifest.json")]
    public async Task Unsafe_manifest_target_is_rejected(string manifestUrl)
    {
        await using var fixture = await Fixture.CreateAsync("{}", html: $"<link rel=\"manifest\" href=\"{manifestUrl}\">");
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.BadRequest);
    }

    /// <summary>A guarded HTTP refusal is not bypassed by retrying the same site through the browser.</summary>
    [Fact]
    public async Task Non_public_dns_target_returns_bad_request()
    {
        await using var fixture = await Fixture.CreateAsync("{}", fetchError: new PublicNetworkAccessDeniedException(),
            browserManifestUrl: "data:application/json,{}");
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.BadRequest);
    }

    /// <summary>Malformed browser-discovered URLs are upstream errors rather than internal server failures.</summary>
    [Fact]
    public async Task Malformed_browser_manifest_url_returns_bad_gateway()
    {
        await using var fixture = await Fixture.CreateAsync("{}", html: "<html></html>", browserManifestUrl: "https://[invalid");
        await AssertProblemAsync(await fixture.FindAsync(), HttpStatusCode.BadGateway);
    }

    /// <summary>Unexpected failures never disclose their internal diagnostic text.</summary>
    [Fact]
    public async Task Unexpected_error_returns_safe_server_error()
    {
        await using var fixture = await Fixture.CreateAsync("{}", fetchError: new InvalidOperationException("secret-marker"));
        var response = await fixture.FindAsync();
        await AssertProblemAsync(response, HttpStatusCode.InternalServerError);
        Assert.DoesNotContain("secret-marker", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Cancellation is preserved both before discovery and when browser navigation fails after cancellation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Request_cancellation_is_not_converted_to_a_detection_error(bool duringBrowser)
    {
        using var cancellation = new CancellationTokenSource();
        var http = new FakeHttpFactory(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") });
        var cache = new WebStringCache(new InMemoryRedisCache(), http, NullLogger<WebStringCache>.Instance);
        var browser = new FakePuppeteer(null, null, () =>
        {
            cancellation.Cancel();
            throw new PuppeteerException("Navigation was interrupted.");
        });
        var detector = new ManifestDetector(cache, browser);
        if (!duringBrowser)
        {
            cancellation.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            detector.DetectRawAsync(new Uri("https://example.com"), NullLogger.Instance, cancellation.Token));
    }

    /// <summary>A request cancelled during DOM inspection must not become a missing-manifest error.</summary>
    [Fact]
    public async Task Cancellation_during_browser_dom_inspection_is_preserved()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = new FakeHttpFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html></html>", Encoding.UTF8, "text/html")
        });
        var cache = new WebStringCache(new InMemoryRedisCache(), http, NullLogger<WebStringCache>.Instance);
        var detector = new ManifestDetector(cache, new FakePuppeteer(null, null, onEvaluate: cancellation.Cancel));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            detector.DetectRawAsync(new Uri("https://example.com"), NullLogger.Instance, cancellation.Token));
    }

    /// <summary>The legacy contract and its inline image sanitization remain unchanged.</summary>
    [Fact]
    public async Task Legacy_endpoint_still_sanitizes_and_returns_its_original_shape()
    {
        await using var fixture = await Fixture.CreateAsync("""{"icons":[{"src":"data:image/png;base64,AAAA"}]}""");
        var response = await fixture.Client.GetAsync("/api/manifests/findManifestLegacyApiV2?site=https%3A%2F%2Fexample.com%2Fapp%2F");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.True(body.TryGetProperty("content", out var content));
        Assert.DoesNotContain("base64,AAAA", content.GetProperty("raw").GetString());
        var original = await ReadJsonAsync(await fixture.FindAsync());
        Assert.Equal("data:image/png;base64,AAAA", original.GetProperty("manifest").GetProperty("icons")[0].GetProperty("src").GetString());
    }

    /// <summary>Reads an independent JSON value from an HTTP response.</summary>
    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());

    /// <summary>Asserts an actionable standard problem response for a failed discovery.</summary>
    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await ReadJsonAsync(response);
        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));
    }

    /// <summary>Hosts real MVC, detection, parsing, and caching with only network and browser IO replaced.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly WebApplication app;

        /// <summary>The HTTP client for the in-memory API host.</summary>
        public HttpClient Client { get; }

        /// <summary>Creates a fixture for the running test application.</summary>
        private Fixture(WebApplication app)
        {
            this.app = app;
            Client = app.GetTestClient();
        }

        /// <summary>Builds a deterministic host with configurable website, manifest, and browser responses.</summary>
        public static async Task<Fixture> CreateAsync(string manifest, string html = "<link rel=\"manifest\" href=\"manifest.json\">",
            HttpStatusCode manifestStatus = HttpStatusCode.OK, HttpStatusCode htmlStatus = HttpStatusCode.OK,
            string? browserManifestUrl = null, string? browserManifest = null, bool cacheManifest = false,
            long? declaredManifestLength = null, Exception? fetchError = null,
            bool failHtmlRead = false, bool failManifestRead = false)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddControllers().AddApplicationPart(typeof(ManifestsController).Assembly);
            builder.Services.AddSingleton<IRedisCache, InMemoryRedisCache>();
            builder.Services.AddSingleton<WebStringCache>();
            builder.Services.AddSingleton<ManifestDetector>();
            builder.Services.AddSingleton<IPuppeteerService>(new FakePuppeteer(browserManifestUrl, browserManifest));
            builder.Services.AddSingleton<IHttpClientFactory>(new FakeHttpFactory(uri =>
            {
                if (fetchError is not null)
                {
                    throw fetchError;
                }
                return uri.AbsolutePath.EndsWith("manifest.json", StringComparison.Ordinal)
                    ? Response(manifest, "application/manifest+json", manifestStatus, declaredManifestLength, failManifestRead)
                    : Response(html, "text/html", htmlStatus, failRead: failHtmlRead);
            }));
            var app = builder.Build();
            app.MapControllers();
            await app.StartAsync();
            if (cacheManifest)
            {
                await app.Services.GetRequiredService<WebStringCache>().UpdateAsync(
                    new Uri("https://example.com/app/manifest.json"), manifest, ["application/manifest+json", "application/json"]);
            }
            return new Fixture(app);
        }

        /// <summary>Invokes the production discovery route.</summary>
        public Task<HttpResponseMessage> FindAsync() =>
            Client.GetAsync("/api/manifests/find?site=https%3A%2F%2Fexample.com%2Fapp%2F");

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }

        /// <summary>Returns a streaming response, avoiding dependence on Content-Length.</summary>
        private static HttpResponseMessage Response(string text, string type, HttpStatusCode status, long? declaredLength = null, bool failRead = false)
        {
            var content = new StreamContent(failRead ? new FailingReadStream() : new NonSeekableStream(Encoding.UTF8.GetBytes(text)));
            content.Headers.ContentType = new MediaTypeHeaderValue(type);
            content.Headers.ContentLength = declaredLength;
            return new HttpResponseMessage(status) { Content = content };
        }
    }

    /// <summary>Prevents StreamContent from computing Content-Length, exercising bounded streaming reads.</summary>
    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        /// <inheritdoc/>
        public override bool CanSeek => false;
    }

    /// <summary>Simulates a connection that ends while reading a successful upstream response body.</summary>
    private sealed class FailingReadStream : MemoryStream
    {
        /// <inheritdoc/>
        public override bool CanSeek => false;

        /// <inheritdoc/>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new HttpIOException(HttpRequestError.ResponseEnded, "secret-marker");
    }

    /// <summary>Replaces outbound HTTP without replacing cache or detector behavior.</summary>
    private sealed class FakeHttpFactory(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler, IHttpClientFactory
    {
        /// <inheritdoc/>
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request.RequestUri!));
        }
    }

    /// <summary>Replaces the external browser process with a deterministic page.</summary>
    private sealed class FakePuppeteer(string? manifestUrl, string? manifest, Action? onNavigate = null, Action? onEvaluate = null) : IPuppeteerService
    {
        /// <inheritdoc/>
        public Task<IPage> NavigateAsync(Uri url)
        {
            onNavigate?.Invoke();
            var page = DispatchProxy.Create<IPage, FakePage>();
            var proxy = (FakePage)(object)page;
            proxy.ManifestUrl = manifestUrl;
            proxy.Manifest = manifest;
            proxy.OnEvaluate = onEvaluate;
            return Task.FromResult(page);
        }

        /// <inheritdoc/>
        public async Task<IPage?> TryNavigate(Uri url, Microsoft.Extensions.Logging.ILogger logger) => await NavigateAsync(url);

        /// <inheritdoc/>
        public Task<int> GetOpenPageCountAsync() => Task.FromResult(0);

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Implements only browser IO used by manifest discovery; unexpected operations fail the test.</summary>
    public class FakePage : DispatchProxy
    {
        /// <summary>The discovered browser manifest URL.</summary>
        public string? ManifestUrl { get; set; }

        /// <summary>The original browser-fetched manifest text.</summary>
        public string? Manifest { get; set; }

        /// <summary>An optional callback for interrupting external browser IO.</summary>
        public Action? OnEvaluate { get; set; }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name.StartsWith("Evaluate", StringComparison.Ordinal) is true)
            {
                OnEvaluate?.Invoke();
            }
            return targetMethod?.Name switch
            {
                "Dispose" => null,
                "EvaluateExpressionAsync" when targetMethod.ReturnType == typeof(Task<string[]>) =>
                    Task.FromResult(ManifestUrl is null ? Array.Empty<string>() : new[] { ManifestUrl }),
                "EvaluateExpressionAsync" => Task.FromResult("<head></head>"),
                "EvaluateFunctionAsync" => Task.FromResult(JsonSerializer.SerializeToElement(new
                {
                    status = 200,
                    text = Manifest,
                    tooLarge = Manifest is not null && Encoding.UTF8.GetByteCount(Manifest) > 2_097_152
                })),
                _ => throw new NotSupportedException(targetMethod?.Name)
            };
        }
    }
}
