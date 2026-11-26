using Microsoft.Net.Http.Headers;
using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Web.Endpoints;

/// <summary>
/// Serves floor plan images (T17b, ADR-038). Signed-in users only (fallback policy); visibility as in
/// <see cref="IFloorPlanQueries"/>. The URL carries the image version, so a matching version is cached privately for a
/// year; the bytes are sent with the content type detected at upload and <c>nosniff</c>.
/// </summary>
public static class FloorPlanEndpoints
{
    public const string ImagePathTemplate = "/floor-plans/{id:guid}/image";

    public static string ImageUrl(Guid floorPlanId, string imageVersion) =>
        $"/floor-plans/{floorPlanId}/image?v={Uri.EscapeDataString(imageVersion)}";

    public static WebApplication MapFloorPlanEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet(ImagePathTemplate, GetImageAsync);
        return app;
    }

    private static async Task<IResult> GetImageAsync(Guid id, string? v, HttpContext context, IFloorPlanQueries queries, CancellationToken cancellationToken)
    {
        var image = await queries.GetImageAsync(id, cancellationToken);
        if (image is null)
        {
            return Results.NotFound();
        }

        var headers = context.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";
        var current = image.Sha256[..16];
        headers[HeaderNames.CacheControl] = string.Equals(v, current, StringComparison.Ordinal)
            ? "private, max-age=31536000, immutable"
            : "private, no-cache";

        return Results.File(image.Data, image.ContentType, entityTag: new EntityTagHeaderValue($"\"{image.Sha256}\""));
    }
}
