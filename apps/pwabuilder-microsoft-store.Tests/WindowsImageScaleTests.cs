using System.IO.Compression;
using PWABuilder.MicrosoftStore.Common;
using PWABuilder.MicrosoftStore.Models;
using Xunit;

namespace PWABuilder.MicrosoftStore.Tests;

/// <summary>
/// Regression tests for the Windows app package scaled image sources. A caller-supplied image for a given scale
/// (priority 1, from <see cref="WindowsAppPackageOptions.Images"/>) must be returned, not dropped. When it was
/// dropped, the Store package omitted the scaled tile and icon images and Windows fell back to upscaling a
/// different size, which showed as incorrectly sized Start menu tiles and app icons. See issue #4874.
/// </summary>
public sealed class WindowsImageScaleTests
{
    private static readonly WebAppManifestContext Manifest = new()
    {
        ManifestUri = new Uri("https://example.com/manifest.json")
    };

    private static ImageScaleSet FiveScales(string prefix) => new()
    {
        Image = new Uri($"https://example.com/{prefix}-100.png"),
        Image125 = new Uri($"https://example.com/{prefix}-125.png"),
        Image150 = new Uri($"https://example.com/{prefix}-150.png"),
        Image200 = new Uri($"https://example.com/{prefix}-200.png"),
        Image400 = new Uri($"https://example.com/{prefix}-400.png")
    };

    [Theory]
    [InlineData(ImageScale.X1, "https://example.com/tile-100.png")]
    [InlineData(ImageScale.X125, "https://example.com/tile-125.png")]
    [InlineData(ImageScale.X150, "https://example.com/tile-150.png")]
    [InlineData(ImageScale.X200, "https://example.com/tile-200.png")]
    [InlineData(ImageScale.X400, "https://example.com/tile-400.png")]
    public void GetImageForScale_ReturnsTheImageForThatScale(ImageScale scale, string expected)
    {
        var set = FiveScales("tile");

        var uri = set.GetImageForScale(scale, Manifest);

        Assert.Equal(new Uri(expected), uri);
    }

    [Fact]
    public void GetImageForScale_ReturnsNullWhenThatScaleWasNotSupplied()
    {
        var set = new ImageScaleSet { Image = new Uri("https://example.com/only-100.png") };

        Assert.Equal(new Uri("https://example.com/only-100.png"), set.GetImageForScale(ImageScale.X1, Manifest));
        Assert.Null(set.GetImageForScale(ImageScale.X200, Manifest));
    }

    [Theory]
    [InlineData(ImageScaleSetType.MediumTile)]
    [InlineData(ImageScaleSetType.SmallTile)]
    [InlineData(ImageScaleSetType.LargeTile)]
    [InlineData(ImageScaleSetType.WideTile)]
    [InlineData(ImageScaleSetType.AppIcon)]
    [InlineData(ImageScaleSetType.StoreLogo)]
    [InlineData(ImageScaleSetType.SplashScreen)]
    public void GetUriFromScale_SurfacesTheSuppliedScaledImageForEverySetType(ImageScaleSetType setType)
    {
        var images = new WindowsImages
        {
            AppIcon = FiveScales("appicon"),
            SmallTile = FiveScales("small"),
            MediumTile = FiveScales("medium"),
            LargeTile = FiveScales("large"),
            WideTile = FiveScales("wide"),
            StoreLogo = FiveScales("store"),
            SplashScreen = FiveScales("splash")
        };

        var uri = images.GetUriFromScale(setType, ImageScale.X200, Manifest);

        Assert.NotNull(uri);
        Assert.EndsWith("-200.png", uri!.ToString());
    }

    /// <summary>
    /// The scaled image is the priority 1 source of an <see cref="ImageSource"/>, so a supplied options image
    /// must win over the web manifest and generated sources. Before the fix this source was always null.
    /// </summary>
    [Fact]
    public void ImageSource_PrefersTheSuppliedScaledImage()
    {
        var images = new WindowsImages { MediumTile = FiveScales("medium") };

        using var zip = EmptyGeneratedImages();
        var source = ImageSource.From(ImageScaleSetType.MediumTile, ImageScale.X150, images, Manifest, zip);

        Assert.Equal("Square150x150Logo.scale-150.png", source.TargetFileName);
        Assert.Equal(new Uri("https://example.com/medium-150.png"), source.AppPackageOptionsSource);
    }

    private static ImageGeneratorServiceZipFile EmptyGeneratedImages()
    {
        var stream = new MemoryStream();
        using (new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
        }

        stream.Position = 0;
        return new ImageGeneratorServiceZipFile(new ZipArchive(stream, ZipArchiveMode.Read));
    }
}
