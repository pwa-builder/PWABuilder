using PWABuilder.MicrosoftStore.Models;
using PWABuilder.MicrosoftStore;
using System.Text.Json;
using System.Xml;
using Xunit;

namespace PWABuilder.MicrosoftStore.Tests;

public sealed class WindowsAppPackageOptionsTests
{
    /// <summary>
    /// Verifies names are safe for the classic Appx manifest after options validation.
    /// </summary>
    [Theory]
    [InlineData(" Example App ", "Example App")]
    [InlineData("Example  App", "Example  App")]
    public async Task ValidateOptions_ProducesValidClassicDisplayNames(string name, string expectedName)
    {
        var options = new WindowsAppPackageOptions
        {
            Url = new Uri("https://example.com"),
            PackageId = "Example.App",
            Version = "1.0.0",
            Name = name
        };
        var settings = new AppSettings { ImageGeneratorApiUrl = new Uri("https://example.com/images") };
        Assert.Empty(options.GetValidationErrors(settings));

        var xml = new XmlDocument();
        xml.LoadXml("""
            <Package xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
              <Identity Name="Example.App" Publisher="CN=Example" Version="1.0.0.0" />
              <Properties><DisplayName>Placeholder</DisplayName><PublisherDisplayName>Publisher</PublisherDisplayName></Properties>
              <Applications><Application><uap:VisualElements DisplayName="Placeholder" Description="Placeholder" BackgroundColor="transparent"><uap:DefaultTile ShortName="Placeholder" /></uap:VisualElements></Application></Applications>
            </Package>
            """);
        await new TestAppxUpdater().UpdateManifest(xml, options);

        Assert.Equal(expectedName, xml.GetElementsByTagName("DisplayName")[0]!.InnerText);
        Assert.Equal(expectedName, ((XmlElement)xml.GetElementsByTagName("uap:VisualElements")[0]!).GetAttribute("DisplayName"));
    }

    /// <summary>
    /// Verifies an omitted name remains available for manifest fallback.
    /// </summary>
    [Fact]
    public void ValidateOptions_PreservesMissingName()
    {
        var options = new WindowsAppPackageOptions
        {
            Url = new Uri("https://example.com"),
            PackageId = "Example.App",
            Version = "1.0.0"
        };

        Assert.Empty(options.GetValidationErrors(new AppSettings { ImageGeneratorApiUrl = new Uri("https://example.com/images") }));
        Assert.Null(options.Name);
    }

    private sealed class TestAppxUpdater : AppxUpdaterBase
    {
        public TestAppxUpdater() : base(null!, null!) { }

        public Task UpdateManifest(XmlDocument xml, WindowsAppPackageOptions options) =>
            UpdateAppxManifest(xml, options, new Version(1, 0, 0), new WebAppManifestContext(),
                new Publisher { CommonName = "CN=Example", DisplayName = "Publisher" });
    }

    /// <summary>
    /// Verifies the API contract no longer advertises the deprecated Windows Actions option.
    /// </summary>
    [Fact]
    public void Serialize_DoesNotExposeWindowsActions()
    {
        var options = new WindowsAppPackageOptions
        {
            Url = new Uri("https://example.com"),
            EnableWebAppWidgets = true
        };

        using var json = JsonSerializer.SerializeToDocument(options, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.False(json.RootElement.TryGetProperty("windowsActions", out _));
        Assert.True(json.RootElement.GetProperty("enableWebAppWidgets").GetBoolean());
        Assert.Null(typeof(WindowsAppPackageOptions).GetProperty("WindowsActions"));
    }

    /// <summary>
    /// Verifies stale client Actions fields are ignored without affecting ordinary packaging or widgets.
    /// </summary>
    [Fact]
    public void Deserialize_IgnoresLegacyWindowsActions()
    {
        const string payload = """
            {
                "url": "https://example.com",
                "packageId": "Example.App",
                "version": "1.0.0",
                "enableWebAppWidgets": true,
                "windowsActions": {
                    "manifest": "retired",
                    "customEntities": "retired",
                    "customEntitiesLocalizations": "retired"
                }
            }
            """;

        var options = JsonSerializer.Deserialize<WindowsAppPackageOptions>(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(options);
        Assert.Equal("Example.App", options.PackageId);
        Assert.True(options.EnableWebAppWidgets);
        Assert.Empty(options.GetValidationErrors(new AppSettings { ImageGeneratorApiUrl = new Uri("https://example.com/images") }));
    }

    /// <summary>
    /// Verifies retired Actions models and processing services are removed from the packaging assembly.
    /// </summary>
    [Theory]
    [InlineData("PWABuilder.MicrosoftStore.Models.WindowsActionsOptions")]
    [InlineData("PWABuilder.MicrosoftStore.Models.WindowsActionsFiles")]
    [InlineData("PWABuilder.MicrosoftStore.Models.WindowsActionsCustomEntityLocalization")]
    [InlineData("PWABuilder.MicrosoftStore.Services.WindowsActionsService")]
    public void PackagingAssembly_DoesNotExposeWindowsActionsTypes(string typeName)
    {
        Assert.Null(typeof(WindowsAppPackageOptions).Assembly.GetType(typeName));
    }
}
