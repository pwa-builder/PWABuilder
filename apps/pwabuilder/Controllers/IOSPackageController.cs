using Microsoft.AspNetCore.Mvc;
using PWABuilder.IOS.Models;
using PWABuilder.IOS.Services;
using PWABuilder.Models;
using PWABuilder.Services;
using Microsoft.PWABuilder.Common;

namespace PWABuilder.IOS.Controllers
{
    [ApiController]
    [Route("api/[controller]/[action]")]
    public class IOSPackageController : ControllerBase
    {
        private readonly ILogger<IOSPackageController> logger;
        private readonly IOSPackageCreator packageCreator;
        private readonly ITelemetryService analyticsService;
        private readonly IUsageAnalytics usage;

        public IOSPackageController(
            IOSPackageCreator packageCreator,
            ITelemetryService analyticsService,
            IUsageAnalytics usage,
            ILogger<IOSPackageController> logger
        )
        {
            this.packageCreator = packageCreator;
            this.analyticsService = analyticsService;
            this.usage = usage;
            this.logger = logger;
        }

        [HttpPost]
        public async Task<FileResult> Create(IOSAppPackageOptions options)
        {
            var analyticsInfo = new AnalyticsInfo();

            if (HttpContext?.Request.Headers != null)
            {
                analyticsInfo.PlatformId = HttpContext.Request.Headers.TryGetValue(
                    "platform-identifier",
                    out var id
                )
                    ? id.ToString()
                    : null;
                analyticsInfo.PlatformIdVersion = HttpContext.Request.Headers.TryGetValue(
                    "platform-identifier-version",
                    out var version
                )
                    ? version.ToString()
                    : null;
                analyticsInfo.CorrelationId = HttpContext.Request.Headers.TryGetValue(
                    "correlation-id",
                    out var corrId
                )
                    ? corrId.ToString()
                    : null;
                analyticsInfo.Referrer = HttpContext.Request.Query.TryGetValue(
                    "ref",
                    out var referrer
                )
                    ? referrer.ToString()
                    : null;
            }

            try
            {
                var optionsValidated = ValidateOptions(options);
                var packageBytes = await packageCreator.Create(optionsValidated);
                await usage.RecordAsync(Request.Headers[UsageMetrics.VisitorHeader].ToString(), UsageMetrics.Ios);
                await analyticsService.Record(
                    optionsValidated.Url.ToString(),
                    success: true,
                    optionsValidated,
                    analyticsInfo,
                    error: null
                );
                return File(packageBytes, "application/zip", $"{options.Name}-ios-app-package.zip");
            }
            catch (Exception error)
            {
                await analyticsService.Record(
                    options.Url ?? "https://EMPTY_URL",
                    success: false,
                    null,
                    analyticsInfo,
                    error: error.ToString()
                );
                throw;
            }
        }

        private IOSAppPackageOptions.Validated ValidateOptions(IOSAppPackageOptions options)
        {
            try
            {
                return options.Validate();
            }
            catch (Exception error)
            {
                logger.LogError(error, "Invalid package options");
                throw;
            }
        }
    }
}
