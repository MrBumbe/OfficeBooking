using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Settings;

/// <summary>
/// The custom logo shown in the header instead of the default mark (T31, ADR-061). At most one row
/// (<see cref="SingletonId"/>). Not audited – the bytes do not belong in the audit trail; the audited
/// <c>app_settings</c> row <c>Branding:Logo</c> records each upload and removal instead.
/// </summary>
public sealed class BrandLogo
{
    /// <summary>The only allowed id: there is one logo for the whole installation.</summary>
    public const int SingletonId = 1;

    /// <summary>Upper size limit; a header logo needs far less.</summary>
    public const int MaxBytes = 512 * 1024;

    public const int MinDimension = 16;

    public const int MaxDimension = 4000;

    public const int ContentTypeMaxLength = 32;

    public const int Sha256Length = 64;

    private BrandLogo()
    {
        ContentType = null!;
        Sha256 = null!;
        Data = null!;
    }

    public int Id { get; private set; }

    /// <summary><c>image/png</c>, <c>image/jpeg</c> or <c>image/webp</c> – detected from the bytes, never from the upload.</summary>
    public string ContentType { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public int SizeBytes { get; private set; }

    /// <summary>Lower-case hex SHA-256 of <see cref="Data"/>; its start is the cache version in the image URL.</summary>
    public string Sha256 { get; private set; }

    public byte[] Data { get; private set; }

    public DateTimeOffset UploadedAt { get; private set; }

    public string? UploadedBy { get; private set; }

    public static BrandLogo Create(BrandLogoImage image, byte[] data, DateTimeOffset now, string? uploadedBy)
    {
        var logo = new BrandLogo { Id = SingletonId };
        logo.Replace(image, data, now, uploadedBy);
        return logo;
    }

    public void Replace(BrandLogoImage image, byte[] data, DateTimeOffset now, string? uploadedBy)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length is 0 or > MaxBytes)
        {
            throw new DomainValidationException("Logo.Size", $"The logo must be between 1 byte and {MaxBytes / 1024} KB.");
        }

        if (image.ContentType is not (BrandLogoImage.Png or BrandLogoImage.Jpeg or BrandLogoImage.Webp))
        {
            throw new DomainValidationException("Logo.ContentType", "The logo must be a PNG, JPEG or WebP image.");
        }

        if (image.Width is < MinDimension or > MaxDimension || image.Height is < MinDimension or > MaxDimension)
        {
            throw new DomainValidationException("Logo.Dimensions", $"The logo must be between {MinDimension} and {MaxDimension} pixels wide and high.");
        }

        if (image.Sha256.Length != Sha256Length)
        {
            throw new DomainValidationException("Logo.Sha256", "The logo hash is invalid.");
        }

        ContentType = image.ContentType;
        Width = image.Width;
        Height = image.Height;
        SizeBytes = data.Length;
        Sha256 = image.Sha256;
        Data = data;
        UploadedAt = now.ToUniversalTime();
        UploadedBy = uploadedBy;
    }
}

/// <summary>What is known about an uploaded logo after inspecting its bytes.</summary>
public sealed record BrandLogoImage(string ContentType, int Width, int Height, string Sha256)
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Webp = "image/webp";
}
