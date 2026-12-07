using System.Globalization;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>
/// Floor plan of a floor (T17b, ADR-038): image metadata plus the layout version. The image bytes live in
/// <see cref="FloorPlanImage"/> (not audited – the audited <see cref="ImageSha256"/> records a replacement), desk positions in
/// <see cref="FloorPlanDesk"/> and area rectangles in <see cref="FloorPlanArea"/>. Positions are fractions (0–1) of the
/// image's width/height, so replacing the image with one of another resolution keeps the layout.
/// </summary>
/// <remarks>
/// One plan per floor for now (unique index on <see cref="FloorId"/>); placements reference the plan, not the floor, so
/// several plans per floor (e.g. one per wing) only need that index relaxed.
/// </remarks>
public sealed class FloorPlan : AuditableEntity, IAudited
{
    public const int ContentTypeMaxLength = 50;
    public const int FileNameMaxLength = 255;
    public const int Sha256Length = 64;

    /// <summary>Largest accepted upload.</summary>
    public const int MaxImageBytes = 10 * 1024 * 1024;

    /// <summary>Bounds for the image's width and height in pixels.</summary>
    public const int MinImageDimension = 50;
    public const int MaxImageDimension = 16_384;

    /// <summary>
    /// Largest accepted width × height (40 megapixels, e.g. 8000 × 5000). Every browser that shows the plan decodes the
    /// whole image (4 bytes per pixel), so a small, highly compressed file must not expand to gigabytes (PT-013).
    /// </summary>
    public const long MaxImagePixels = 40_000_000;

    private FloorPlan()
    {
        ImageContentType = null!;
        ImageSha256 = null!;
    }

    public Guid FloorId { get; private set; }

    /// <summary><c>image/png</c>, <c>image/jpeg</c> or <c>image/webp</c> – detected from the file content, never from the upload.</summary>
    public string ImageContentType { get; private set; }

    public int ImageWidth { get; private set; }

    public int ImageHeight { get; private set; }

    public int ImageSizeBytes { get; private set; }

    /// <summary>Lower-case hex SHA-256 of the image (cache key of the image URL).</summary>
    public string ImageSha256 { get; private set; }

    /// <summary>Uploaded file name (display only).</summary>
    public string? FileName { get; private set; }

    /// <summary>Incremented on every layout save; makes the save an audited change of the plan row (and bumps its row version).</summary>
    public int LayoutVersion { get; private set; }

    public static FloorPlan Create(Guid floorId, FloorPlanImageInfo image)
    {
        var plan = new FloorPlan { FloorId = Guard.NotEmpty(floorId, nameof(FloorId)) };
        plan.ReplaceImage(image);
        return plan;
    }

    public void ReplaceImage(FloorPlanImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ImageContentType = image.ContentType switch
        {
            FloorPlanImageInfo.Png or FloorPlanImageInfo.Jpeg or FloorPlanImageInfo.Webp => image.ContentType,
            _ => throw new DomainValidationException("Image.Type", "The floor plan must be a PNG, JPEG or WebP image."),
        };
        var width = Guard.Range(image.Width, "Image width", MinImageDimension, MaxImageDimension);
        var height = Guard.Range(image.Height, "Image height", MinImageDimension, MaxImageDimension);
        if ((long)width * height > MaxImagePixels)
        {
            throw new DomainValidationException("Image.Pixels", $"The image must have at most {MaxImagePixels / 1_000_000} megapixels.");
        }

        ImageWidth = width;
        ImageHeight = height;
        ImageSizeBytes = Guard.Range(image.SizeBytes, "Image size", 1, MaxImageBytes);
        if (image.Sha256.Length != Sha256Length || !image.Sha256.All(Uri.IsHexDigit))
        {
            throw new DomainValidationException("Image.Hash", "The image hash must be a SHA-256 hex string.");
        }

        ImageSha256 = image.Sha256.ToLowerInvariant();
        FileName = Guard.Optional(image.FileName, nameof(FileName), FileNameMaxLength);
    }

    public void MarkLayoutChanged() => LayoutVersion++;
}

/// <summary>What is known about an uploaded image after inspecting its bytes.</summary>
public sealed record FloorPlanImageInfo(string ContentType, int Width, int Height, int SizeBytes, string Sha256, string? FileName)
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Webp = "image/webp";
}

/// <summary>The bytes of a floor plan image (1:1 with <see cref="FloorPlan"/>; deleted with it).</summary>
public sealed class FloorPlanImage
{
    private FloorPlanImage()
    {
        Data = null!;
    }

    public Guid FloorPlanId { get; private set; }

    public byte[] Data { get; private set; }

    public static FloorPlanImage Create(Guid floorPlanId, byte[] data) =>
        new() { FloorPlanId = Guard.NotEmpty(floorPlanId, nameof(FloorPlanId)), Data = CheckData(data) };

    public void Replace(byte[] data) => Data = CheckData(data);

    private static byte[] CheckData(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length is 0 or > FloorPlan.MaxImageBytes)
        {
            throw new DomainValidationException("Image.Size", $"The image must be between 1 byte and {FloorPlan.MaxImageBytes / (1024 * 1024)} MB.");
        }

        return data;
    }
}

/// <summary>
/// Position of a desk on a floor plan (centre of the marker). A desk is on at most one plan. Optionally the desk has a
/// <em>shape</em> (T17g, ADR-042): a rectangle of <see cref="Width"/> × <see cref="Height"/> rotated by
/// <see cref="Rotation"/> around the centre; without one it is shown as a dot/label marker.
/// </summary>
public sealed class FloorPlanDesk : Entity, IAudited
{
    /// <summary>Smallest side of a desk shape (fraction of the image width).</summary>
    public const double MinSize = 0.002;

    /// <summary>Largest side of a desk shape (fraction of the image width).</summary>
    public const double MaxSize = 0.5;

    private FloorPlanDesk()
    {
    }

    public Guid FloorPlanId { get; private set; }

    public Guid DeskId { get; private set; }

    /// <summary>Horizontal position of the centre as a fraction of the image width (0 = left edge).</summary>
    public double X { get; private set; }

    /// <summary>Vertical position of the centre as a fraction of the image height (0 = top edge).</summary>
    public double Y { get; private set; }

    /// <summary>
    /// Width of the desk shape before rotation as a fraction of the image <b>width</b>; <c>null</c> = dot marker.
    /// </summary>
    public double? Width { get; private set; }

    /// <summary>
    /// Height (depth) of the desk shape before rotation – also a fraction of the image <b>width</b>, so the shape keeps its
    /// proportions when rotated on a non-square image. <c>null</c> = dot marker.
    /// </summary>
    public double? Height { get; private set; }

    /// <summary>Clockwise rotation in degrees, 0 ≤ value &lt; 360 (1 decimal). Always 0 without a shape.</summary>
    public double Rotation { get; private set; }

    public bool HasShape => Width is not null && Height is not null;

    public static FloorPlanDesk Create(Guid floorPlanId, Guid deskId, double x, double y)
    {
        var placement = new FloorPlanDesk
        {
            FloorPlanId = Guard.NotEmpty(floorPlanId, nameof(FloorPlanId)),
            DeskId = Guard.NotEmpty(deskId, nameof(DeskId)),
        };
        placement.MoveTo(x, y);
        return placement;
    }

    public void MoveTo(double x, double y)
    {
        X = PlanCoordinate.Check(x, nameof(X));
        Y = PlanCoordinate.Check(y, nameof(Y));
    }

    /// <summary>
    /// Sets the desk's shape. Both sizes <c>null</c> = dot marker (rotation reset to 0); otherwise both must be between
    /// <see cref="MinSize"/> and <see cref="MaxSize"/>. The rotation is normalised to 0–360°.
    /// </summary>
    public void SetShape(double? width, double? height, double rotation)
    {
        if (width is null && height is null)
        {
            ResetToDot();
            return;
        }

        if (width is null || height is null)
        {
            throw new DomainValidationException("Desk.ShapeIncomplete", "A desk shape needs both a width and a height.");
        }

        var w = CheckSize(width.Value, nameof(Width));
        var h = CheckSize(height.Value, nameof(Height));
        (Width, Height, Rotation) = (w, h, PlanRotation.Normalize(rotation));
    }

    /// <summary>Removes the shape: the desk is shown as a dot/label marker again.</summary>
    public void ResetToDot() => (Width, Height, Rotation) = (null, null, 0);

    private static double CheckSize(double value, string field)
    {
        if (!double.IsFinite(value) || value < MinSize - PlanCoordinate.Tolerance || value > MaxSize + PlanCoordinate.Tolerance)
        {
            throw new DomainValidationException(
                $"Desk.{field}.OutOfRange",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The desk {field.ToLowerInvariant()} must be between {MinSize * 100:0.#} % and {MaxSize * 100:0} % of the plan width."));
        }

        return Math.Clamp(Math.Round(value, PlanCoordinate.Decimals, MidpointRounding.AwayFromZero), MinSize, MaxSize);
    }
}

/// <summary>Rotation of a desk shape: degrees, clockwise, normalised to 0 ≤ value &lt; 360 with 1 decimal.</summary>
public static class PlanRotation
{
    public const int Decimals = 1;

    public static double Normalize(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            throw new DomainValidationException("Desk.Rotation.Invalid", "The desk rotation must be a number of degrees.");
        }

        var value = Math.Round(degrees % 360, Decimals, MidpointRounding.AwayFromZero);
        if (value < 0)
        {
            value += 360;
        }

        return value >= 360 ? 0 : value + 0.0; // + 0.0 turns -0 into 0
    }
}

/// <summary>Rectangle that marks an area on a floor plan (top-left corner + size, all fractions of the image).</summary>
public sealed class FloorPlanArea : Entity, IAudited
{
    /// <summary>Smallest width/height of an area rectangle (as a fraction of the image).</summary>
    public const double MinSize = 0.01;

    private FloorPlanArea()
    {
    }

    public Guid FloorPlanId { get; private set; }

    public Guid AreaId { get; private set; }

    public double X { get; private set; }

    public double Y { get; private set; }

    public double Width { get; private set; }

    public double Height { get; private set; }

    public static FloorPlanArea Create(Guid floorPlanId, Guid areaId, double x, double y, double width, double height)
    {
        var shape = new FloorPlanArea
        {
            FloorPlanId = Guard.NotEmpty(floorPlanId, nameof(FloorPlanId)),
            AreaId = Guard.NotEmpty(areaId, nameof(AreaId)),
        };
        shape.Set(x, y, width, height);
        return shape;
    }

    public void Set(double x, double y, double width, double height)
    {
        var left = PlanCoordinate.Check(x, nameof(X));
        var top = PlanCoordinate.Check(y, nameof(Y));
        var w = PlanCoordinate.Check(width, nameof(Width));
        var h = PlanCoordinate.Check(height, nameof(Height));
        if (w < MinSize || h < MinSize)
        {
            throw new DomainValidationException("Area.TooSmall", "An area rectangle must be at least 1 % of the plan wide and high.");
        }

        if (left + w > 1 + PlanCoordinate.Tolerance || top + h > 1 + PlanCoordinate.Tolerance)
        {
            throw new DomainValidationException("Area.OutOfBounds", "An area rectangle must lie inside the plan.");
        }

        (X, Y, Width, Height) = (left, top, Math.Min(w, 1 - left), Math.Min(h, 1 - top));
    }
}

/// <summary>Plan coordinates are fractions 0–1 of the image, stored with 4 decimals (0.01 % of the image).</summary>
public static class PlanCoordinate
{
    public const int Decimals = 4;

    /// <summary>Rounding slack for "inside the plan" checks.</summary>
    public const double Tolerance = 0.0001;

    public static double Check(double value, string field)
    {
        if (!double.IsFinite(value) || value < 0 || value > 1)
        {
            throw new DomainValidationException($"{field}.OutOfRange", $"{field} must be between 0 and 1 (a fraction of the plan).");
        }

        return Math.Round(value, Decimals, MidpointRounding.AwayFromZero);
    }
}
