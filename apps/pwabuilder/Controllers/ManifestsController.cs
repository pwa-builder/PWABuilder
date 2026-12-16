using Microsoft.AspNetCore.Mvc;
using PWABuilder.Common;
using PWABuilder.Models;
using PWABuilder.Services;
using System.Text.Json;

namespace PWABuilder.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ManifestsController : ControllerBase
{
    private readonly ILogger<ManifestsController> logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ManifestsController"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    public ManifestsController(ILogger<ManifestsController> logger)
    {
        this.logger = logger;
    }

    /// <summary>Finds a website's original web manifest, returning HTTP errors when detection fails.</summary>
    /// <param name="site">The public HTTPS website URL.</param>
    /// <param name="detector">The manifest discovery service.</param>
    /// <param name="cancellationToken">The request cancellation token.</param>
    /// <returns>The manifest URL and original JSON object, limited to a 2 MB serialized response.</returns>
    [HttpGet("find")]
    public async Task<IActionResult> Find([FromQuery] string? site, [FromServices] ManifestDetector detector, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(site, UriKind.Absolute, out var siteUrl) || !siteUrl.IsAbsoluteInternetHttps() || !string.IsNullOrEmpty(siteUrl.UserInfo))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid website URL",
                detail: "Site must be an absolute HTTPS URL pointing to a public address, without credentials.");
        }
        try
        {
            var detection = await detector.DetectRawAsync(siteUrl, logger, cancellationToken);
            var json = JsonSerializer.SerializeToUtf8Bytes(new { manifestUrl = detection.Url.AbsoluteUri, manifest = detection.Manifest });
            if (json.Length > ManifestDetector.MaxResultSizeInBytes)
            {
                return Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Manifest result too large",
                    detail: "The complete JSON response, including the manifest URL, exceeds the 2 MB limit (2097152 UTF-8 bytes).");
            }
            return File(json, "application/json");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ManifestDetectionException error)
        {
            logger.LogWarning(error, "Manifest discovery failed with HTTP {statusCode}.", error.StatusCode);
            return Problem(statusCode: error.StatusCode, title: "Manifest detection failed", detail: error.Message);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Unexpected manifest discovery failure.");
            return Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Manifest detection failed",
                detail: "An unexpected error occurred while detecting the manifest.");
        }
    }

    /// <summary>
    /// Creates a new web manifest for the specified URL.
    /// </summary>
    /// <param name="url">The URL of the site to create the web manifest for.</param>
    /// <param name="manifestCreatorService">The manifest creation service.</param>
    /// <returns>A new web manifest for the specified site.</returns>
    [HttpPost("create")]
    public async Task<IActionResult> Create([FromQuery] Uri url, [FromServices] ManifestCreator manifestCreatorService, CancellationToken cancellationToken)
    {
        if (!url.IsAbsoluteUri)
        {
            url = new Uri($"https://{url}", UriKind.Absolute);
        }

        if (!url.IsAbsoluteInternetHttpOrHttps())
        {
            return BadRequest("URL must be an absolute HTTP or HTTPS URI pointing to a public address.");
        }

        try
        {
            var manifest = await manifestCreatorService.Create(url, cancellationToken);
            return Ok(manifest);
        }
        catch (Exception error) when (PublicNetworkGuard.IsAccessDenied(error))
        {
            return BadRequest("URL must point to a public address.");
        }
    }

    /// <summary>
    /// Attempts to get a web manifest from our web string cache from a previous manifest detection. If not found, it will attempt to fetch it from the network.
    /// The purpose here is to handle scenarios where app packaging fails to fetch the web manifest, but we previously fetched it via ManifestDetectionService.
    /// </summary>
    /// <param name="manifestUrl">The URL of the web manifest to fetch.</param>
    /// <param name="webStringCache">The web string cache service.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The web manifest content. If not found in cache, it will be fetched from the network. If there is an error fetching from the network, that HTTP result will be returned.</returns>
    [HttpGet("getFromCacheOrProxy")]
    public async Task<IActionResult> GetFromCacheOrProxy([FromQuery] Uri manifestUrl, [FromServices] WebStringCache webStringCache, [FromServices] ManifestDetector detector, CancellationToken cancellationToken)
    {
        if (!manifestUrl.IsAbsoluteInternetHttps())
        {
            return BadRequest("Manifest URL must be an absolute HTTPS URI pointing to a non-local address.");
        }

        // See if we have the manifest in our web string cache.
        string? manifestContent;
        try
        {
            manifestContent = await webStringCache.GetOrFetchAsync(manifestUrl, Constants.ManifestMimeTypes, logger: null, cancelToken: cancellationToken);
        }
        catch (HttpRequestException httpRequestEx) when (httpRequestEx.StatusCode != null)
        {
            return StatusCode((int)httpRequestEx.StatusCode.Value, httpRequestEx.Message);
        }
        catch (Exception error) when (PublicNetworkGuard.IsAccessDenied(error))
        {
            return BadRequest("Manifest URL must point to a public address.");
        }

        if (string.IsNullOrEmpty(manifestContent) && Uri.TryCreate(manifestUrl.Scheme + "://" + manifestUrl.Host, UriKind.Absolute, out var hostUrl))
        {
            logger.LogInformation("Couldn't find manifest for {url} from web cache. Trying via manifest detector.", manifestUrl);
            var manifestDetection = await detector.TryDetectAsync(hostUrl, logger, cancellationToken);
            if (manifestDetection != null && string.Equals(manifestDetection.Url.ToString(), manifestUrl.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("Found manifest content for {manifestUrl} via manifest detector.", manifestUrl);
                manifestContent = manifestDetection.ManifestRaw;
            }
        }

        if (string.IsNullOrEmpty(manifestContent))
        {
            return NotFound($"No manifest found at {manifestUrl}");
        }

        return Content(manifestContent, "application/manifest+json");
    }

    /// <summary>
    /// Provides a legacy API endpoint for finding web manifests, compatible with the old PWABuilder API v2 service. 
    /// This is used by the MS Store packaging service to detect a manifest for a given site URL.
    /// </summary>
    /// <param name="site">The website to detect the web manifest for.</param>
    /// <param name="detector">The manifest detection service.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns></returns>
    [HttpGet("findManifestLegacyApiV2")]
    public async Task<IActionResult> FindManifestLegacyApiV2([FromQuery] Uri site, [FromServices] ManifestDetector detector, CancellationToken cancellationToken)
    {
        if (!site.IsAbsoluteInternetHttps())
        {
            return BadRequest("Site URL must be an absolute HTTPS URI pointing to a non-local address.");
        }

        try
        {
            var manifestContext = await detector.TryDetectAsync(site, logger, cancellationToken);
            if (manifestContext != null)
            {
                return Ok(new
                {
                    content = new
                    {
                        url = manifestContext.Url,
                        json = manifestContext.Manifest,
                        raw = manifestContext.ManifestRaw
                    }
                });
            }
            else // Couldn't find manifest.
            {
                // Yes, we return OK 200 here with an error response, rather than 4xx, to support legacy existing behavior from the old API.
                return Ok(new
                {
                    Error = new
                    {
                        Message = "Unable to detect manifest"
                    }
                });
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Legacy manifest detection for {site} failed with exception.", site);
            return Ok(new
            {
                Error = new
                {
                    Message = "Unable to detect manifest due to exception"
                }
            });
        }
    }
}