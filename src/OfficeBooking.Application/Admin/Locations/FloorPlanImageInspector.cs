using System.Security.Cryptography;
using OfficeBooking.Application.Common.Images;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>
/// Checks an uploaded floor plan image (T17b, ADR-038): type and pixel size from <see cref="ImageFormatDetector"/>, then
/// the floor plan limits. The image is stored and served unchanged with the detected content type.
/// </summary>
public static class FloorPlanImageInspector
{
    public const string UnsupportedType = "The file is not a PNG, JPEG or WebP image.";

    /// <summary>
    /// Inspects <paramref name="data"/>. Returns <c>false</c> with a user-facing <paramref name="error"/> when the file is
    /// empty, too large, of another type, truncated, or its size is outside
    /// <see cref="FloorPlan.MinImageDimension"/>–<see cref="FloorPlan.MaxImageDimension"/> pixels, or it has more than
    /// <see cref="FloorPlan.MaxImagePixels"/> pixels in total.
    /// </summary>
    public static bool TryInspect(ReadOnlySpan<byte> data, string? fileName, out FloorPlanImageInfo? info, out string error)
    {
        info = null;
        error = string.Empty;
        if (data.IsEmpty)
        {
            error = "The file is empty.";
            return false;
        }

        if (data.Length > FloorPlan.MaxImageBytes)
        {
            error = $"The file is too large (max {FloorPlan.MaxImageBytes / (1024 * 1024)} MB).";
            return false;
        }

        var detected = ImageFormatDetector.Detect(data);
        if (detected is not { } image)
        {
            error = UnsupportedType;
            return false;
        }

        if (image.Width is < FloorPlan.MinImageDimension or > FloorPlan.MaxImageDimension
            || image.Height is < FloorPlan.MinImageDimension or > FloorPlan.MaxImageDimension)
        {
            error = $"The image must be between {FloorPlan.MinImageDimension} and {FloorPlan.MaxImageDimension} pixels wide and high "
                + $"(this one is {image.Width} × {image.Height}).";
            return false;
        }

        if ((long)image.Width * image.Height > FloorPlan.MaxImagePixels)
        {
            error = $"The image has too many pixels (max {FloorPlan.MaxImagePixels / 1_000_000} megapixels, e.g. 8000 × 5000; "
                + $"this one is {image.Width} × {image.Height}). Scale it down and upload it again.";
            return false;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(data));
        info = new FloorPlanImageInfo(image.ContentType, image.Width, image.Height, data.Length, hash, CleanFileName(fileName));
        return true;
    }

    /// <summary>Only the last path segment, without control characters, at most <see cref="FloorPlan.FileNameMaxLength"/> characters.</summary>
    public static string? CleanFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = fileName.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        name = new string([.. name.Where(c => !char.IsControl(c))]).Trim();
        if (name.Length > FloorPlan.FileNameMaxLength)
        {
            name = name[..FloorPlan.FileNameMaxLength];
        }

        return name.Length == 0 ? null : name;
    }
}
