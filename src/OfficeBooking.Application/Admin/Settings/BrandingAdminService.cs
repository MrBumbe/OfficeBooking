using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Images;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Admin.Settings;

/// <summary>
/// Branding on the System settings page (T31, ADR-061): custom app name, "show the name next to the logo" and the logo
/// itself. Global Admins only. Name and option live in <c>app_settings</c> (audited); the logo bytes in
/// <c>brand_logos</c> with an audited description row (<see cref="BrandingSettingKeys.Logo"/>).
/// </summary>
public interface IBrandingAdminService
{
    Task<AdminResult<BrandingDetails>> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the name and option, and replaces the logo when <paramref name="logo"/> is given – all or nothing.
    /// <paramref name="versionStamp"/> is <see cref="BrandingDetails.VersionStamp"/> of the rendered form.
    /// </summary>
    Task<AdminResult> SaveAsync(BrandingInput input, BrandingLogoUpload? logo, string? versionStamp, CancellationToken cancellationToken = default);

    /// <summary>Removes the logo; the default mark is shown again.</summary>
    Task<AdminResult> RemoveLogoAsync(string? versionStamp, CancellationToken cancellationToken = default);
}

/// <summary>Form values. An empty name means the default name.</summary>
public sealed class BrandingInput
{
    public string? Name { get; set; }

    public bool ShowNameWithLogo { get; set; } = true;
}

/// <summary>An uploaded logo file.</summary>
public sealed record BrandingLogoUpload(byte[] Data, string? FileName);

/// <summary>
/// The stored branding for the settings form: <c>StoredName</c> is the custom name, or empty when the default applies.
/// </summary>
public sealed record BrandingDetails(
    string StoredName,
    bool ShowNameWithLogo,
    BrandLogoDetails? Logo,
    DateTimeOffset? NameModifiedAt,
    string? NameModifiedBy,
    string VersionStamp);

/// <summary>The uploaded logo (without its bytes).</summary>
public sealed record BrandLogoDetails(
    string Version, string ContentType, int Width, int Height, int SizeBytes, DateTimeOffset UploadedAt, string? UploadedBy);

/// <summary>Checks an uploaded logo (T31): PNG, JPEG or WebP by content, size and pixel limits of <see cref="BrandLogo"/>.</summary>
public static class BrandLogoInspector
{
    public static bool TryInspect(ReadOnlySpan<byte> data, out BrandLogoImage? image, out string error)
    {
        image = null;
        error = string.Empty;
        if (data.IsEmpty)
        {
            error = "The file is empty.";
            return false;
        }

        if (data.Length > BrandLogo.MaxBytes)
        {
            error = $"The file is too large (max {BrandLogo.MaxBytes / 1024} KB).";
            return false;
        }

        if (ImageFormatDetector.Detect(data) is not { } detected)
        {
            error = LooksLikeSvg(data)
                ? "SVG images are not supported. Save the logo as PNG (best with a transparent background), JPEG or WebP."
                : "The file is not a PNG, JPEG or WebP image.";
            return false;
        }

        if (detected.Width is < BrandLogo.MinDimension or > BrandLogo.MaxDimension
            || detected.Height is < BrandLogo.MinDimension or > BrandLogo.MaxDimension)
        {
            error = $"The image must be between {BrandLogo.MinDimension} and {BrandLogo.MaxDimension} pixels wide and high "
                + $"(this one is {detected.Width} × {detected.Height}).";
            return false;
        }

        image = new BrandLogoImage(detected.ContentType, detected.Width, detected.Height, Convert.ToHexStringLower(SHA256.HashData(data)));
        return true;
    }

    private static bool LooksLikeSvg(ReadOnlySpan<byte> data)
    {
        var head = System.Text.Encoding.UTF8.GetString(data[..Math.Min(data.Length, 1024)]);
        return head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }
}

/// <inheritdoc cref="IBrandingAdminService"/>
public sealed partial class BrandingAdminService(
    IAppDbContext db,
    IAccessScope scope,
    IClock clock,
    ICurrentActor actor,
    IBrandingProvider branding,
    ILogger<BrandingAdminService> logger) : IBrandingAdminService
{
    private const string Module = "Admin";

    public async Task<AdminResult<BrandingDetails>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsGlobalAdmin)
        {
            LogForbidden("ViewBranding");
            return AdminResult<BrandingDetails>.From(AdminResult.Forbidden());
        }

        var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var nameRow = state.Row(BrandingSettingKeys.Name);
        var name = AppBranding.NormalizeName(nameRow?.Value, out _) ?? string.Empty;
        var logo = state.Logo is { } l
            ? new BrandLogoDetails(BrandLogoReference.VersionOf(l.Sha256), l.ContentType, l.Width, l.Height, l.SizeBytes, l.UploadedAt, l.UploadedBy)
            : null;
        return AdminResult<BrandingDetails>.Ok(new BrandingDetails(
            name,
            BrandingSettingKeys.ParseBool(state.Row(BrandingSettingKeys.ShowNameWithLogo)?.Value, true),
            logo,
            nameRow?.ModifiedAt,
            nameRow?.ModifiedBy,
            VersionStamp(state)));
    }

    public async Task<AdminResult> SaveAsync(BrandingInput input, BrandingLogoUpload? logo, string? versionStamp, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string action = "SaveBranding";
        using var _ = logger.BeginOperation(Module, action);

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action);
            return AdminResult.Forbidden();
        }

        if (AppBranding.NormalizeName(input.Name, out var nameError) is not { } name)
        {
            LogInvalid(nameof(BrandingInput.Name));
            return AdminResult.Invalid(nameof(BrandingInput.Name), nameError);
        }

        BrandLogoImage? image = null;
        if (logo is not null && !BrandLogoInspector.TryInspect(logo.Data, out image, out var logoError))
        {
            LogInvalid("Logo");
            return AdminResult.Invalid("Logo", logoError);
        }

        var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(VersionStamp(state), versionStamp ?? string.Empty, StringComparison.Ordinal))
        {
            LogConflict();
            return AdminResult.Conflict();
        }

        var now = clock.UtcNow;
        var changed = new List<string>();
        if (SetValue(state, BrandingSettingKeys.Name, name, string.Empty, "Custom app name; empty = OfficeBooking.", now))
        {
            changed.Add(BrandingSettingKeys.Name);
        }

        if (SetValue(state, BrandingSettingKeys.ShowNameWithLogo, BrandingSettingKeys.FormatBool(input.ShowNameWithLogo),
                BrandingSettingKeys.FormatBool(true), "Show the app name next to the logo.", now))
        {
            changed.Add(BrandingSettingKeys.ShowNameWithLogo);
        }

        if (logo is not null && image is not null && image.Sha256 != state.Logo?.Sha256)
        {
            if (state.Logo is { } existing)
            {
                existing.Replace(image, logo.Data, now, actor.Name);
            }
            else
            {
                db.BrandLogos.Add(BrandLogo.Create(image, logo.Data, now, actor.Name));
            }

            var description = string.Create(CultureInfo.InvariantCulture,
                $"{image.ContentType}, {image.Width}×{image.Height} px, {logo.Data.Length} bytes, sha256 {image.Sha256}");
            if (FloorPlanImageInspector.CleanFileName(logo.FileName) is { } fileName)
            {
                description += ", " + fileName;
            }

            SetValue(state, BrandingSettingKeys.Logo, description, null, "The uploaded logo (the image itself is not audited).", now);
            changed.Add(BrandingSettingKeys.Logo);
        }

        if (changed.Count == 0)
        {
            return AdminResult.Ok();
        }

        return await SaveChangesAsync(string.Join(", ", changed), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdminResult> RemoveLogoAsync(string? versionStamp, CancellationToken cancellationToken = default)
    {
        const string action = "RemoveLogo";
        using var _ = logger.BeginOperation(Module, action);

        if (!scope.IsGlobalAdmin)
        {
            LogForbidden(action);
            return AdminResult.Forbidden();
        }

        var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(VersionStamp(state), versionStamp ?? string.Empty, StringComparison.Ordinal))
        {
            LogConflict();
            return AdminResult.Conflict();
        }

        if (state.Logo is null)
        {
            return AdminResult.Ok();
        }

        db.BrandLogos.Remove(state.Logo);
        if (state.Row(BrandingSettingKeys.Logo) is { } row)
        {
            db.AppSettings.Remove(row);
        }

        return await SaveChangesAsync("logo removed", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets a setting row. No row and the default value: nothing is stored. <paramref name="defaultValue"/> <c>null</c> =
    /// always store. Returns whether anything changed.
    /// </summary>
    private bool SetValue(BrandingState state, string key, string value, string? defaultValue, string description, DateTimeOffset now)
    {
        if (state.Row(key) is { } row)
        {
            if (row.Value == value)
            {
                return false;
            }

            row.SetValue(value, now, actor.Name);
            return true;
        }

        if (value == defaultValue)
        {
            return false;
        }

        db.AppSettings.Add(AppSetting.Create(key, value, description, now, actor.Name));
        return true;
    }

    private async Task<AdminResult> SaveChangesAsync(string what, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or UniqueConstraintViolationException)
        {
            LogConflict();
            return AdminResult.Conflict();
        }
        finally
        {
            branding.Invalidate();
        }

        LogSaved(what);
        return AdminResult.Ok();
    }

    private async Task<BrandingState> LoadAsync(CancellationToken cancellationToken)
    {
        var keys = BrandingSettingKeys.All.Select(AppSetting.NormalizeKey).ToList();
        var rows = await db.AppSettings
            .Where(s => keys.Contains(s.NormalizedKey))
            .ToDictionaryAsync(s => s.NormalizedKey, cancellationToken)
            .ConfigureAwait(false);
        var logo = await db.BrandLogos
            .FirstOrDefaultAsync(l => l.Id == BrandLogo.SingletonId, cancellationToken)
            .ConfigureAwait(false);
        return new BrandingState(rows, logo);
    }

    /// <summary>Row versions of the branding rows ("-" = none): a change by someone else invalidates the form.</summary>
    private string VersionStamp(BrandingState state) => string.Join(
        '.',
        BrandingSettingKeys.All
            .Select(k => state.Row(k) is { } row ? RowVersions.Get(db.AppSettings.Entry(row)) : "-")
            .Append(state.Logo is { } logo ? RowVersions.Get(db.BrandLogos.Entry(logo)) : "-"));

    [LoggerMessage(Level = LogLevel.Information, Message = "Branding saved: {Changed}")]
    private partial void LogSaved(string changed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forbidden: {Action} requires the Global Admin role")]
    private partial void LogForbidden(string action);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Branding rejected: invalid {Field}")]
    private partial void LogInvalid(string field);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Branding not saved: changed by someone else meanwhile")]
    private partial void LogConflict();

    private sealed record BrandingState(Dictionary<string, AppSetting> Rows, BrandLogo? Logo)
    {
        public AppSetting? Row(string key) => Rows.GetValueOrDefault(AppSetting.NormalizeKey(key));
    }
}
