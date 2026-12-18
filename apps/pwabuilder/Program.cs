using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.PWABuilder.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using PWABuilder.Services;
using PWABuilder.Common;
using PWABuilder.IOS.Services;
using PWABuilder.Models;
using PWABuilder.Utils;
using PWABuilder.Validations.Services;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

var configuration = new ConfigurationBuilder()
        .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true) // load base settings
        .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true, reloadOnChange: true) // load environment-specific settings
        .AddJsonFile("local.settings.json", optional: true, reloadOnChange: true) // load local settings
        .AddEnvironmentVariables();
builder.Configuration.AddConfiguration(configuration.Build());

// Remove duplicate logging.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

// App settings
var appSettings = builder.Configuration.GetSection("AppSettings");
var aiOptions = AppInsights.setUpAppInsights(appSettings);
builder.Services.Configure<AppSettings>(appSettings);
builder.Services.AddApplicationInsightsTelemetry(aiOptions);
JsonConvert.DefaultSettings = () =>
    new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() };

// Add services to the container.
builder.Services.AddSingleton<ViteEntryPointProvider>();
builder.Services.AddSingleton<IPuppeteerService, PuppeteerService>();
builder.Services.AddTransient<TempDirectory>();
builder.Services.AddTransient<IOSImageWriter>();
builder.Services.AddTransient<IOSPackageCreator>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddMemoryCache();
if (builder.Environment.IsDevelopment())
{
    // In development, we use an in-memory queue for analysis jobs and store package jobs. This prevents issues around using Azure Managed Identity authentication locally.
    builder.Services.AddSingleton<IAnalysisJobQueue, InMemoryAnalysisJobQueue>();

    // In development, we use an in-memory database for Analysis objects. This makes local development and testing simpler, as we don't need to connect to Redis.
    builder.Services.AddSingleton<IAnalysisStore, InMemoryAnalysisStore>();

    // In development, we use an in-memory cache instead of Redis. This allows us to run the app without needing a Redis instance running locally.
    builder.Services.AddSingleton<IRedisCache, InMemoryRedisCache>();

    // In development, we use an in-memory blob storage service.
    builder.Services.AddSingleton<IBlobStorageService, InMemoryBlobStorageService>();
    builder.Services.AddSingleton<InMemoryUsageAnalytics>();
    builder.Services.AddSingleton<IUsageAnalytics>(services => services.GetRequiredService<InMemoryUsageAnalytics>());
    builder.Services.AddSingleton<IUsageStatistics>(services => services.GetRequiredService<InMemoryUsageAnalytics>());
}
else
{
    // In production, we use Azure Queue Storage for the analysis job queue.
    builder.Services.AddSingleton<IAnalysisJobQueue, AzureStorageAnalysisJobQueue>();

    // In production, analyses are stored in Cosmos DB.
    builder.Services.AddSingleton<IAnalysisStore, CosmosAnalysisStore>();

    // In production, we use Redis as a backing store for queues and other transient data.
    builder.Services.AddSingleton<IRedisCache, RedisCache>();

    // In production, we use Azure Storage for blob storage.
    builder.Services.AddSingleton<IBlobStorageService, AzureStorageService>();
    builder.Services.AddSingleton(services =>
    {
        var settings = services.GetRequiredService<IOptions<AppSettings>>().Value;
        return new CosmosUsageAnalytics(settings.AzureCosmosAccountEndpoint, settings.AzureCosmosDatabaseName,
            settings.AzureCosmosUsageContainerName, settings.AzureManagedIdentityApplicationId,
            settings.AzureCosmosLocalConnectionString, services.GetRequiredService<ILogger<CosmosUsageAnalytics>>(),
            services.GetRequiredService<TimeProvider>());
    });
    builder.Services.AddSingleton<IUsageAnalytics>(services => services.GetRequiredService<CosmosUsageAnalytics>());
    builder.Services.AddSingleton<IUsageStatistics, CosmosUsageStatistics>();
}
builder.Services.AddSingleton<WebStringCache>();
builder.Services.AddHostedService<AnalysisJobProcessor>();
builder.Services.AddSingleton<AnalysisJobProcessorHealthMonitor>();
builder.Services.AddSingleton<ManifestDetector>();
builder.Services.AddSingleton<ServiceWorkerDetector>();
builder.Services.AddSingleton<ManifestCreator>();
builder.Services.AddSingleton<GeneralWebAppCapabilityDetector>();
builder.Services.AddHttpClient();
builder.Services.AddScoped<ITelemetryService, TelemetryService>();
builder.Services.AddSingleton<ILighthouseService, LighthouseService>();
builder.Services.AddSingleton<ManifestAnalyzer>();
builder.Services.AddSingleton<IServiceWorkerAnalyzer, ServiceWorkerAnalyzer>();
builder.Services.AddSingleton<IImageValidationService, ImageValidationService>();
builder.Services.AddSingleton<IUrlRedirectResolver, UrlRedirectResolver>();
builder.Services.AddSingleton<StoreImageCreator>();
builder.Services.AddSingleton(services =>
{
    // Create a single, reusable Puppeteer browser instance. This can be used across different requests so that we're not spinning up multiple browsers for each request.
    var env = services.GetRequiredService<IHostEnvironment>();
    return PuppeteerService.CreateBrowserAsync(env);
});
builder.Services.AddControllersWithViews();
var supportAdminConfigured = builder.Services.AddSupportAdmin(builder.Configuration);
builder.Services.AddScoped<SupportDiagnosticsService>();
// An HTTP client with the PWABuilderHttpAgent string appended. 
// It fetches user-supplied URLs, so it only connects to public IP addresses (SSRF protection).
builder.Services.AddHttpClient(Constants.PwaBuilderAgentHttpClient, client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd($"{Constants.DesktopUserAgent} PWABuilderHttpAgent");
})
.ConfigurePrimaryHttpMessageHandler(PublicNetworkGuard.CreateHandler);

builder
    .Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.DefaultIgnoreCondition = System
            .Text
            .Json
            .Serialization
            .JsonIgnoreCondition
            .WhenWritingNull;
    });

// Configure HSTS for production
if (!builder.Environment.IsDevelopment())
{
    builder.Services.AddHsts(options =>
    {
        options.Preload = true;
        options.IncludeSubDomains = true;
        options.MaxAge = TimeSpan.FromDays(365);
        options.ExcludedHosts.Clear(); // Clear any default exclusions
    });


}

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(options =>
    {
        options.AddPolicy(
            "AllowAllOrigins",
            builder =>
            {
                builder.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader();
            }
        );
    });
}

var app = builder.Build();

// Configure forwarded headers FIRST - this must be before any other middleware
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};

// For Azure App Service and other cloud providers, trust all proxies
forwardedHeadersOptions.KnownIPNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();

app.UseForwardedHeaders(forwardedHeadersOptions);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseRouting();
app.UseSupportAdmin(supportAdminConfigured);
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseWebSockets(); // used for hot module reload with Vite local dev server.
    app.UseCors("AllowAllOrigins");

    // For development, tell ASP.NET to serve .ts files. This is needed for Vite to serve web workers.
    var contentFileProvider = new FileExtensionContentTypeProvider();
    contentFileProvider.Mappings[".ts"] = "application/javascript";
    app.UseStaticFiles(
        new StaticFileOptions
        {
            FileProvider = new ViteStaticFileProvider(
                builder.Environment.WebRootPath,
                builder.Environment.ContentRootPath
            ),
            ServeUnknownFileTypes = true,
            ContentTypeProvider = contentFileProvider,
        }
    );
}
else
{
    app.UseStaticFiles();
}

app.Run();