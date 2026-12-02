using System.Buffers.Binary;

namespace OfficeBooking.Application.Common.Images;

/// <summary>
/// Identifies an uploaded image from its bytes (floor plans T17b/ADR-038, logo T31/ADR-061): PNG, JPEG or WebP only – the
/// type the browser claims and the file extension are ignored. Reads the pixel size from the header without decoding the
/// image (no image library).
/// </summary>
public static class ImageFormatDetector
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Webp = "image/webp";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The detected type and pixel size, or <c>null</c> when the bytes are not a (complete) PNG, JPEG or WebP header.</summary>
    public static DetectedImage? Detect(ReadOnlySpan<byte> data) => TryPng(data) ?? TryJpeg(data) ?? TryWebp(data);

    private static DetectedImage? TryPng(ReadOnlySpan<byte> data)
    {
        // Signature, then the IHDR chunk: length (4), "IHDR", width (4, big endian), height (4).
        if (data.Length < 24 || !data[..8].SequenceEqual(PngSignature) || !data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
        return Make(Png, width, height);
    }

    private static DetectedImage? TryJpeg(ReadOnlySpan<byte> data)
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
                return Make(Jpeg, width, height);
            }

            pos += 2 + length;
        }

        return null;
    }

    private static DetectedImage? TryWebp(ReadOnlySpan<byte> data)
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
            return Make(Webp, (uint)width, (uint)height);
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            // Signature 0x2F, then width-1 (14 bits) and height-1 (14 bits), little endian.
            if (payload[0] != 0x2F)
            {
                return null;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4));
            return Make(Webp, (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8X"u8))
        {
            // Flags (4), canvas width-1 (24 bits), canvas height-1 (24 bits), little endian.
            var width = payload[4] | (payload[5] << 8) | (payload[6] << 16);
            var height = payload[7] | (payload[8] << 8) | (payload[9] << 16);
            return Make(Webp, (uint)width + 1, (uint)height + 1);
        }

        return null;
    }

    private static DetectedImage Make(string contentType, uint width, uint height) =>
        new(contentType, (int)Math.Min(width, int.MaxValue), (int)Math.Min(height, int.MaxValue));
}

/// <summary>An image type and its pixel size as read from the file header.</summary>
public readonly record struct DetectedImage(string ContentType, int Width, int Height);
