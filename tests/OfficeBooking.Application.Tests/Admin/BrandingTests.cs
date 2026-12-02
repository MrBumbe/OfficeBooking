using System.Text;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Tests.Admin;

/// <summary>Branding rules (T31, ADR-061): name normalisation and limits, logo inspection, when the name is shown.</summary>
public class BrandingTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    [InlineData("  Acme   Desk\tBooking ", "Acme Desk Booking")]
    [InlineData("Åkesson & Co <Desks>", "Åkesson & Co <Desks>")]
    public void NormalizeName_TrimsAndCollapsesWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, AppBranding.NormalizeName(input, out var error));
        Assert.Empty(error);
    }

    [Fact]
    public void NormalizeName_AllowsThirtyCharacters_RejectsMore()
    {
        Assert.Equal(new string('x', AppBranding.NameMaxLength), AppBranding.NormalizeName(new string('x', 30), out _));
        Assert.Equal(new string('x', 30), AppBranding.NormalizeName("  " + new string('x', 30) + "  ", out _)); // trimmed first

        Assert.Null(AppBranding.NormalizeName(new string('x', 31), out var error));
        Assert.Contains("at most 30 characters", error, StringComparison.Ordinal);
        Assert.Equal(20, AppBranding.NameRecommendedLength);
    }

    [Fact]
    public void NormalizeName_RejectsControlCharacters()
    {
        Assert.Null(AppBranding.NormalizeName("Acme\u0000Desks", out var error));
        Assert.Contains("control characters", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowName_AlwaysWithoutLogo_OptionalWithLogo()
    {
        var logo = new BrandLogoReference("abc", 100, 40);

        Assert.True(new AppBranding("Acme", true, false, null).ShowName);
        Assert.False(new AppBranding("Acme", true, false, logo).ShowName);
        Assert.True(new AppBranding("Acme", true, true, logo).ShowName);
        Assert.Equal("OfficeBooking", AppBranding.Default.Name);
        Assert.False(AppBranding.Default.IsCustomName);
    }

    [Fact]
    public void Inspector_AcceptsPng_WithSizeAndHash()
    {
        var png = FloorPlanImageInspectorTests.Png(300, 80);

        Assert.True(BrandLogoInspector.TryInspect(png, out var image, out var error), error);
        Assert.Equal(BrandLogoImage.Png, image!.ContentType);
        Assert.Equal((300, 80), (image.Width, image.Height));
        Assert.Equal(64, image.Sha256.Length);
        Assert.Equal(image.Sha256, image.Sha256.ToLowerInvariant());
    }

    [Theory]
    [InlineData("svg", "SVG images are not supported")]
    [InlineData("text", "not a PNG, JPEG or WebP")]
    [InlineData("empty", "empty")]
    [InlineData("small", "between 16 and 4000 pixels")]
    [InlineData("wide", "between 16 and 4000 pixels")]
    [InlineData("large", "too large (max 512 KB)")]
    public void Inspector_RejectsOtherFiles(string kind, string message)
    {
        byte[] data = kind switch
        {
            "svg" => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"),
            "text" => Encoding.UTF8.GetBytes("hello"),
            "empty" => [],
            "small" => FloorPlanImageInspectorTests.Png(15, 40),
            "wide" => FloorPlanImageInspectorTests.Png(4001, 40),
            _ => [.. FloorPlanImageInspectorTests.Png(100, 40), .. new byte[BrandLogo.MaxBytes]],
        };

        Assert.False(BrandLogoInspector.TryInspect(data, out var image, out var error));
        Assert.Null(image);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Fact]
    public void LogoVersion_IsTheStartOfTheHash()
    {
        Assert.Equal("0123456789abcdef", BrandLogoReference.VersionOf("0123456789abcdef" + new string('0', 48)));
    }
}
