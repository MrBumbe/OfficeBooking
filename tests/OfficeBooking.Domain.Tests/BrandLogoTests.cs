using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Domain.Tests;

/// <summary>The custom logo entity (T31, ADR-061).</summary>
public class BrandLogoTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(1));
    private static readonly string Sha = new('a', 64);

    [Fact]
    public void Create_IsTheSingleton_WithSizeAndUtcTime()
    {
        var logo = BrandLogo.Create(new BrandLogoImage(BrandLogoImage.Png, 300, 80, Sha), new byte[1234], Now, @"DOMAIN\jdoe");

        Assert.Equal(BrandLogo.SingletonId, logo.Id);
        Assert.Equal(1234, logo.SizeBytes);
        Assert.Equal((300, 80), (logo.Width, logo.Height));
        Assert.Equal(TimeSpan.Zero, logo.UploadedAt.Offset);
        Assert.Equal(@"DOMAIN\jdoe", logo.UploadedBy);
    }

    [Fact]
    public void Replace_ChangesEverything()
    {
        var logo = BrandLogo.Create(new BrandLogoImage(BrandLogoImage.Png, 300, 80, Sha), new byte[10], Now, null);

        logo.Replace(new BrandLogoImage(BrandLogoImage.Webp, 120, 120, new string('b', 64)), new byte[20], Now.AddDays(1), @"DOMAIN\jdoe");

        Assert.Equal(BrandLogoImage.Webp, logo.ContentType);
        Assert.Equal(20, logo.SizeBytes);
        Assert.Equal(new string('b', 64), logo.Sha256);
    }

    [Theory]
    [InlineData("image/svg+xml", 100, 40, 10)]
    [InlineData("image/png", 15, 40, 10)]
    [InlineData("image/png", 100, 4001, 10)]
    [InlineData("image/png", 100, 40, 0)]
    [InlineData("image/png", 100, 40, BrandLogo.MaxBytes + 1)]
    public void Create_RejectsInvalidImages(string contentType, int width, int height, int bytes)
    {
        Assert.Throws<DomainValidationException>(() =>
            BrandLogo.Create(new BrandLogoImage(contentType, width, height, Sha), new byte[bytes], Now, null));
    }
}
