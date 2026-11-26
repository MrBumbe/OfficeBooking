using System.Buffers.Binary;
using System.Security.Cryptography;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>
/// Identifies an uploaded floor plan image from its bytes (T17b, ADR-038): PNG, JPEG or WebP only – the type the browser
/// claims and the file extension are ignored. Reads the pixel size from the header without decoding the image (no image
/// library); the image is stored and served unchanged with the detected content type.
/// </summary>
public static class FloorPlanImageInspector
{
    public const string UnsupportedType = "The file is not a PNG, JPEG or WebP image.";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Inspects <paramref name="data"/>. Returns <c>false</c> with a user-facing <paramref name="error"/> when the file is
    /// empty, too large, of another type, truncated, or its size is outside
    /// <see cref="FloorPlan.MinImageDimension"/>–<see cref="FloorPlan.MaxImageDimension"/> pixels.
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

        var detected = TryPng(data) ?? TryJpeg(data) ?? TryWebp(data);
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

    private static Detected? TryPng(ReadOnlySpan<byte> data)
    {
        // Signature, then the IHDR chunk: length (4), "IHDR", width (4, big endian), height (4).
        if (data.Length < 24 || !data[..8].SequenceEqual(PngSignature) || !data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
        return Make(FloorPlanImageInfo.Png, width, height);
    }

    private static Detected? TryJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8 || data[2] != 0xFF)
        {
            return null;
        }

        // Walk the marker segments up to the first start-of-frame (SOFn), which holds the size.
        var pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF)
            {
                return null;
            }

            var marker = data[pos + 1];
            if (marker == 0xFF)
            {
                pos++; // fill byte
                continue;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                pos += 2; // markers without a length
                continue;
            }

            if (marker is 0xD9 or 0xDA)
            {
                return null; // end of image / start of scan before any frame header
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 2, 2));
            if (length < 2)
            {
                return null;
            }

            var isFrame = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
            if (isFrame)
            {
                // length (2), precision (1), height (2), width (2)
                if (pos + 9 > data.Length)
                {
                    return null;
                }

                var height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 5, 2));
                var width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 7, 2));
                return Make(FloorPlanImageInfo.Jpeg, width, height);
            }

            pos += 2 + length;
        }

        return null;
    }

    private static Detected? TryWebp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return null;
        }

        var chunk = data.Slice(12, 4);
        var payload = data[20..];
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // Frame tag (3), start code 9D 01 2A, then 14-bit width and height (little endian).
            if (payload[3] != 0x9D || payload[4] != 0x01 || payload[5] != 0x2A)
            {
                return null;
            }

            var width = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2)) & 0x3FFF;
            var height = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2)) & 0x3FFF;
            return Make(FloorPlanImageInfo.Webp, (uint)width, (uint)height);
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            // Signature 0x2F, then width-1 (14 bits) and height-1 (14 bits), little endian.
            if (payload[0] != 0x2F)
            {
                return null;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4));
            return Make(FloorPlanImageInfo.Webp, (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8X"u8))
        {
            // Flags (4), canvas width-1 (24 bits), canvas height-1 (24 bits), little endian.
            var width = payload[4] | (payload[5] << 8) | (payload[6] << 16);
            var height = payload[7] | (payload[8] << 8) | (payload[9] << 16);
            return Make(FloorPlanImageInfo.Webp, (uint)width + 1, (uint)height + 1);
        }

        return null;
    }

    private static Detected Make(string contentType, uint width, uint height) =>
        new(contentType, (int)Math.Min(width, int.MaxValue), (int)Math.Min(height, int.MaxValue));

    private readonly record struct Detected(string ContentType, int Width, int Height);
}
