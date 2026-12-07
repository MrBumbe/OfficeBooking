using System.Buffers.Binary;
using System.Text;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Application.Tests.Admin;

public class FloorPlanImageInspectorTests
{
    [Fact]
    public void Png_IsDetectedWithItsSize()
    {
        var data = Png(1200, 800);

        Assert.True(FloorPlanImageInspector.TryInspect(data, "C:\\plans\\floor 1.png", out var info, out var error), error);

        Assert.Equal(FloorPlanImageInfo.Png, info!.ContentType);
        Assert.Equal((1200, 800), (info.Width, info.Height));
        Assert.Equal(data.Length, info.SizeBytes);
        Assert.Equal(64, info.Sha256.Length);
        Assert.Equal("floor 1.png", info.FileName); // path removed
    }

    [Fact]
    public void Jpeg_SizeIsReadFromTheFrameHeader_AfterOtherSegments()
    {
        var data = Jpeg(640, 480);

        Assert.True(FloorPlanImageInspector.TryInspect(data, "plan.jpg", out var info, out var error), error);

        Assert.Equal(FloorPlanImageInfo.Jpeg, info!.ContentType);
        Assert.Equal((640, 480), (info.Width, info.Height));
    }

    [Theory]
    [InlineData("VP8 ")]
    [InlineData("VP8L")]
    [InlineData("VP8X")]
    public void Webp_AllHeaderVariants(string chunk)
    {
        var data = Webp(chunk, 1000, 700);

        Assert.True(FloorPlanImageInspector.TryInspect(data, "plan.webp", out var info, out var error), error);

        Assert.Equal(FloorPlanImageInfo.Webp, info!.ContentType);
        Assert.Equal((1000, 700), (info.Width, info.Height));
    }

    public static TheoryData<string, byte[]> Rejected => new()
    {
        { "empty", [] },
        { "svg", Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>") },
        { "gif", Encoding.ASCII.GetBytes("GIF89a\u0064\u0000\u0064\u0000.....................") },
        { "html renamed to png", Encoding.UTF8.GetBytes("<html><body>not an image</body></html>") },
        { "truncated png", Png(100, 100)[..20] },
        { "jpeg without frame", [0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02] },
        { "too small", Png(10, 10) },
        { "too large", Png(20_000, 100) },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void OtherOrBrokenFiles_AreRejected(string name, byte[] data)
    {
        Assert.False(FloorPlanImageInspector.TryInspect(data, name, out var info, out var error));
        Assert.Null(info);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void FileLargerThanTheLimit_IsRejected()
    {
        var data = new byte[FloorPlan.MaxImageBytes + 1];
        Png(100, 100).CopyTo(data, 0);

        Assert.False(FloorPlanImageInspector.TryInspect(data, "big.png", out _, out var error));
        Assert.Contains("too large", error, StringComparison.Ordinal);
    }

    /// <summary>PT-013: a small, highly compressed file must not decode to gigabytes in every viewer's browser.</summary>
    [Theory]
    [InlineData(16_384, 16_384, false)] // each side within the limit, 268 megapixels in total
    [InlineData(10_000, 4_001, false)]
    [InlineData(8_000, 5_000, true)] // exactly 40 megapixels
    [InlineData(16_384, 2_000, true)] // long, narrow plan
    public void TotalPixels_AreLimited(int width, int height, bool accepted)
    {
        var data = Png(width, height);

        Assert.Equal(accepted, FloorPlanImageInspector.TryInspect(data, "plan.png", out _, out var error));
        Assert.Equal(accepted, error.Length == 0);
    }

    [Fact]
    public void FloorPlan_RefusesTooManyPixels_AlsoWithoutTheInspector()
    {
        var plan = FloorPlan.Create(Guid.CreateVersion7(), new FloorPlanImageInfo(FloorPlanImageInfo.Png, 800, 600, 1000, new string('a', 64), "a.png"));

        var error = Assert.Throws<OfficeBooking.Domain.Common.DomainValidationException>(() =>
            plan.ReplaceImage(new FloorPlanImageInfo(FloorPlanImageInfo.Png, 16_384, 16_384, 1000, new string('a', 64), "b.png")));
        Assert.Contains("megapixels", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("/tmp/x/plan.PNG", "plan.PNG")]
    [InlineData("a\u0000b.png", "ab.png")]
    public void CleanFileName(string? input, string? expected)
    {
        Assert.Equal(expected, FloorPlanImageInspector.CleanFileName(input));
    }

    // Header-only test files (the inspector never decodes pixels).
    internal static byte[] Png(int width, int height)
    {
        var data = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }.CopyTo(data, 0);
        "IHDR"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)height);
        data[24] = 8; // bit depth
        data[25] = 2; // colour type
        return data;
    }

    private static byte[] Jpeg(int width, int height)
    {
        var app0 = new byte[] { 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 };
        var dqt = new byte[] { 0xFF, 0xDB, 0x00, 0x04, 0x00, 0x01 };
        var sof = new byte[] { 0xFF, 0xC0, 0x00, 0x11, 0x08, 0, 0, 0, 0, 0x03, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1 };
        BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(5), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(7), (ushort)width);
        return [0xFF, 0xD8, .. app0, .. dqt, .. sof, 0xFF, 0xD9];
    }

    private static byte[] Webp(string chunk, int width, int height)
    {
        var data = new byte[40];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        Encoding.ASCII.GetBytes(chunk).CopyTo(data, 12);
        var p = data.AsSpan(20);
        switch (chunk)
        {
            case "VP8 ":
                p[3] = 0x9D;
                p[4] = 0x01;
                p[5] = 0x2A;
                BinaryPrimitives.WriteUInt16LittleEndian(p[6..], (ushort)width);
                BinaryPrimitives.WriteUInt16LittleEndian(p[8..], (ushort)height);
                break;
            case "VP8L":
                p[0] = 0x2F;
                BinaryPrimitives.WriteUInt32LittleEndian(p[1..], (uint)(width - 1) | ((uint)(height - 1) << 14));
                break;
            default:
                var w = width - 1;
                var h = height - 1;
                p[4] = (byte)w;
                p[5] = (byte)(w >> 8);
                p[6] = (byte)(w >> 16);
                p[7] = (byte)h;
                p[8] = (byte)(h >> 8);
                p[9] = (byte)(h >> 16);
                break;
        }

        return data;
    }
}
