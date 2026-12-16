using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using Microsoft.ApplicationInsights.AspNetCore.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PWABuilder.MicrosoftStore.Common;
using PWABuilder.MicrosoftStore.Models;
using PWABuilder.MicrosoftStore.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.PWABuilder.Common;

namespace PWABuilder.MicrosoftStore;

public class Startup
{
    readonly string AllowedOriginsPolicyName = "allowedOrigins";

    public Startup(IConfiguration configuration)
    {
        Configuration = configuration;
    }

    public IConfiguration Configuration { get; }

    // This method gets called by the runtime. Use this method to add services to the container.
    public void ConfigureServices(IServiceCollection services)
    {
        services.Configure<AppSettings>(Configuration.GetSection("AppSettings"));

        // Validate Windows SDK directory exists
        ValidateWindowsSdkDirectory();

        services.AddCors(options =>
        {
            options.AddPolicy(
                name: AllowedOriginsPolicyName,
                builder =>
                    builder
                        .SetIsOriginAllowed(CheckAllowedOriginCors)
                        .AllowAnyHeader()
                        .AllowAnyMethod()
            );
        });

        var appSettings = Configuration.GetSection("AppSettings");
        var appInsightsOptions = setUpAppInsights(appSettings);

        services.AddTransient<PwaBuilderWrapper>();
        services.AddTransient<WindowsAppPackageCreator>();
        services.AddTransient<WindowsAppPackageInspector>();
        services.AddTransient<WindowsAppPackageUpdater>();
        services.AddTransient<WindowsAppPackageBundler>();
        services.AddTransient<LooseLayoutPackager>();
        services.AddTransient<SpartanWindowsPackageCreator>();
        services.AddTransient<ModernWindowsPackageCreator>();
        services.AddTransient<ClassicWindowsPackageCreator>();
        services.AddTransient<ImageGenerator>();
        services.AddTransient<WebManifestFinder>();
        services.AddTransient<MakePriWrapper>();
        services.AddTransient<MakeAppxWrapper>();
        services.AddTransient<TempDirectory>();
        services.AddSingleton<CosmosDbService>();
        services.AddSingleton<IMsStorePackageStore>(provider => provider.GetRequiredService<CosmosDbService>());
        services.AddSingleton<SfEdgeClient>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IUsageAnalytics>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<AppSettings>>().Value;
            return new CosmosUsageAnalytics(
                string.IsNullOrWhiteSpace(settings.UsageCosmosEndpoint) ? settings.CosmosDbEndpoint : settings.UsageCosmosEndpoint,
                string.IsNullOrWhiteSpace(settings.UsageCosmosDatabaseName) ? settings.CosmosDbDatabaseName : settings.UsageCosmosDatabaseName,
                settings.CosmosDbUsageContainerName, settings.AzureManagedIdentityApplicationId ?? "",
                "", provider.GetRequiredService<ILogger<CosmosUsageAnalytics>>(), TimeProvider.System);
        });
        services.AddHostedService<StorePwaService>();
        services.AddTransient<Analytics>();
        services.AddSingleton<ZombieProcessKiller>();
        services.AddTransient<ProcessRunner>();
        services.AddApplicationInsightsTelemetry(appInsightsOptions);
        services.AddHttpClient();
        // Fetches user-supplied URLs (manifests, icons), so it only connects to public IP addresses (SSRF protection).
        services
            .AddHttpClient(PublicNetworkGuard.HttpClientName, client => client.AddLatestEdgeUserAgent())
            .ConfigurePrimaryHttpMessageHandler(PublicNetworkGuard.CreateHandler);
        services
            .AddHttpClient(
                "NoRedirectClient",
                client =>
                {
                    client.AddLatestEdgeUserAgent();
                }
            )
            .ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler { AllowAutoRedirect = false }
            );

        services.AddControllers();
    }

    static ApplicationInsightsServiceOptions setUpAppInsights(IConfigurationSection appSettings)
    {
        // Prefer the connection string from AppSettings, but fall back to the platform-provided
        // APPLICATIONINSIGHTS_CONNECTION_STRING environment variable that Azure App Service injects.
        // Without this fallback the app sent no telemetry in Production, where AppSettings leaves it blank.
        var connectionString = appSettings["ApplicationInsightsConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
        }

        var aiOptions = new ApplicationInsightsServiceOptions();
        // Enable request tracking so failed requests (5xx) and their server-side exceptions surface in App Insights.
        aiOptions.EnableRequestTrackingTelemetryModule = true;
        aiOptions.EnableDependencyTrackingTelemetryModule = true;
        aiOptions.EnableHeartbeat = false;
        aiOptions.EnableAzureInstanceMetadataTelemetryModule = false;
        aiOptions.EnableActiveTelemetryConfigurationSetup = false;
        aiOptions.EnableAdaptiveSampling = false;
        aiOptions.EnableAppServicesHeartbeatTelemetryModule = false;
        aiOptions.EnableAuthenticationTrackingJavaScript = false;
        aiOptions.ConnectionString = connectionString;
        return aiOptions;
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        app.UseDeveloperExceptionPage();
        app.UseHttpsRedirection();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseCors(AllowedOriginsPolicyName);
        app.UseAuthorization();
        app.UseEndpoints(endpoints =>
        {
            endpoints.MapControllers();
        });
    }

    private bool CheckAllowedOriginCors(string origin)
    {
        //Add to this list if more domains call this service
        var allowedOrigins = new[]
        {
            "https://www.pwabuilder.com",
            "https://pwabuilder.com",
            "https://preview.pwabuilder.com",
            "https://localhost:3333",
            "https://localhost:3000",
            "http://localhost:3333",
            "http://localhost:3000",
            "https://localhost:8000",
            "http://localhost:8000",
            "https://localhost:7217",
            "http://localhost:5777",
            "https://nice-field-047c1420f.azurestaticapps.net",
            "https://partner.microsoft.com",
            "https://brave-grass-02c461d10.1.azurestaticapps.net",
            "https://pwabuilder-summer25-consolidation.azurewebsites.net",
        };
        return allowedOrigins.Any(o => origin.Contains(o, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Validates that the Windows SDK directory specified in AppSettings exists on disk.
    /// Throws an exception if the directory is not found.
    /// </summary>
    private void ValidateWindowsSdkDirectory()
    {
        var appSettings = Configuration.GetSection("AppSettings");
        var windowsSdkDirectory = appSettings["WindowsSdkDirectory"];

        if (string.IsNullOrWhiteSpace(windowsSdkDirectory))
        {
            throw new InvalidOperationException(
                "WindowsSdkDirectory is not configured in AppSettings. " +
                "Please ensure the Windows SDK is installed and the correct path is specified in configuration.");
        }

        if (!Directory.Exists(windowsSdkDirectory))
        {
            throw new DirectoryNotFoundException(
                $"Windows SDK directory not found: '{windowsSdkDirectory}'. " +
                "Please ensure the Windows SDK is properly installed. " +
                "Expected tools like makeappx.exe should be available in this directory.");
        }

        // Additional validation: check if makeappx.exe exists in the SDK directory
        var makeAppxPath = Path.Combine(windowsSdkDirectory, "makeappx.exe");
        if (!File.Exists(makeAppxPath))
        {
            throw new FileNotFoundException(
                $"Required tool 'makeappx.exe' not found in Windows SDK directory: '{windowsSdkDirectory}'. " +
                "Please ensure the Windows SDK is properly installed with MSIX packaging tools.");
        }

        Console.WriteLine($"✓ Windows SDK validated successfully at: {windowsSdkDirectory}");
    }
}
