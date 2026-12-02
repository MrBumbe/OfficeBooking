using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Settings;

namespace OfficeBooking.Application.Common.Branding;

/// <summary>
/// The app name and logo in effect (T31, ADR-061). Used everywhere the product name appears: header, browser tab title,
/// footer, printed reports and e-mails.
/// </summary>
/// <param name="Name">Custom name, or <see cref="DefaultName"/> when none is set.</param>
/// <param name="IsCustomName">A Global Admin has set a name.</param>
/// <param name="ShowNameWithLogo">Show <see cref="Name"/> next to the logo (always shown when there is no logo).</param>
/// <param name="Logo">The uploaded logo, or <c>null</c> for the default mark.</param>
public sealed record AppBranding(string Name, bool IsCustomName, bool ShowNameWithLogo, BrandLogoReference? Logo)
{
    /// <summary>The product name, used when no custom name is set.</summary>
    public const string DefaultName = "OfficeBooking";

    /// <summary>Hard limit for the custom name (owner decision, ADR-061).</summary>
    public const int NameMaxLength = 30;

    /// <summary>Names up to this length fit next to the menu on all screen widths; longer ones may be shortened with "…".</summary>
    public const int NameRecommendedLength = 20;

    public static AppBranding Default { get; } = new(DefaultName, false, true, null);

    /// <summary>Whether the header shows the name as text.</summary>
    public bool ShowName => Logo is null || ShowNameWithLogo;

    /// <summary>
    /// The name as it will be stored: trimmed, runs of whitespace collapsed to one space. Returns <c>null</c> with a
    /// user-facing <paramref name="error"/> when it is too long or contains control characters. Empty = use the default.
    /// </summary>
    public static string? NormalizeName(string? name, out string error)
    {
        error = string.Empty;
        var parts = (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var normalized = string.Join(' ', parts);
        if (normalized.Any(char.IsControl))
        {
            error = "The name cannot contain control characters.";
            return null;
        }

        if (normalized.Length > NameMaxLength)
        {
            error = $"The name can be at most {NameMaxLength} characters.";
            return null;
        }

        return normalized;
    }
}

/// <summary>The current logo: <see cref="Version"/> goes into the image URL (cache busting); size in pixels.</summary>
public sealed record BrandLogoReference(string Version, int Width, int Height)
{
    /// <summary>Largest height the header shows a logo at (CSS <c>.ob-brand-logo</c>, desktop).</summary>
    public const int HeaderMaxHeight = 40;

    /// <summary>Largest width the header shows a logo at (CSS <c>.ob-brand-logo</c>, desktop).</summary>
    public const int HeaderMaxWidth = 180;

    /// <summary>
    /// The logo's width in the header in CSS pixels: scaled down (never up) to fit <see cref="HeaderMaxHeight"/> ×
    /// <see cref="HeaderMaxWidth"/>, proportions kept. Used so the brand never shrinks below its logo.
    /// </summary>
    public int HeaderWidth
    {
        get
        {
            var scale = Math.Min(1.0, Math.Min((double)HeaderMaxHeight / Height, (double)HeaderMaxWidth / Width));
            return Math.Max(1, (int)Math.Ceiling(Width * scale));
        }
    }

    /// <summary>The URL version of a logo hash.</summary>
    public static string VersionOf(string sha256)
    {
        ArgumentNullException.ThrowIfNull(sha256);
        return sha256.Length > 16 ? sha256[..16] : sha256;
    }
}

/// <summary>Logo bytes for the image endpoint.</summary>
public sealed record BrandLogoContent(byte[] Data, string ContentType, string Sha256);

/// <summary>The <c>app_settings</c> keys of the branding (T31). A missing row means the default.</summary>
public static class BrandingSettingKeys
{
    /// <summary>Custom app name; empty or missing = <see cref="AppBranding.DefaultName"/>.</summary>
    public const string Name = "Branding:Name";

    /// <summary><c>true</c>/<c>false</c>; missing = <c>true</c>.</summary>
    public const string ShowNameWithLogo = "Branding:ShowNameWithLogo";

    /// <summary>
    /// Description of the current logo (hash, type, size, file name). Written on every upload and deleted on removal,
    /// so the audit trail records logo changes without the image bytes.
    /// </summary>
    public const string Logo = "Branding:Logo";

    public static IReadOnlyList<string> All { get; } = [Name, ShowNameWithLogo, Logo];

    public static bool ParseBool(string? value, bool defaultValue) =>
        bool.TryParse(value, out var parsed) ? parsed : defaultValue;

    public static string FormatBool(bool value) => value ? "true" : "false";
}

/// <summary>
/// Reads the branding for every page (T31). Cached in memory for <see cref="BrandingProvider.CacheDuration"/> and cleared by the admin
/// service after a change, so a change shows at once on this server and within a minute on others (web farm).
/// </summary>
public interface IBrandingProvider
{
    Task<AppBranding> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>The logo bytes, or <c>null</c> when none is uploaded. Not cached – the browser caches the versioned URL.</summary>
    Task<BrandLogoContent?> GetLogoAsync(CancellationToken cancellationToken = default);

    /// <summary>Drops the cached branding (after a change).</summary>
    void Invalidate();
}

/// <inheritdoc cref="IBrandingProvider"/>
/// <remarks>
/// Singleton: reads through a new scope. A database error never breaks a page – the default branding is used and the
/// read is retried after <see cref="RetryAfterFailure"/>.
/// </remarks>
public sealed partial class BrandingProvider(IServiceScopeFactory scopes, IClock clock, ILogger<BrandingProvider> logger) : IBrandingProvider
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(15);

    private volatile CacheEntry? cached;

    public async Task<AppBranding> GetAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        if (cached is { } entry && entry.ExpiresAt > now)
        {
            return entry.Branding;
        }

        AppBranding branding;
        TimeSpan lifetime;
        try
        {
            branding = await LoadAsync(cancellationToken).ConfigureAwait(false);
            lifetime = CacheDuration;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogLoadFailed(ex);
            branding = cached?.Branding ?? AppBranding.Default;
            lifetime = RetryAfterFailure;
        }

        cached = new CacheEntry(branding, now + lifetime);
        return branding;
    }

    public async Task<BrandLogoContent?> GetLogoAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.BrandLogos.AsNoTracking()
            .Where(l => l.Id == BrandLogo.SingletonId)
            .Select(l => new BrandLogoContent(l.Data, l.ContentType, l.Sha256))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public void Invalidate() => cached = null;

    private async Task<AppBranding> LoadAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var keys = BrandingSettingKeys.All.Select(AppSetting.NormalizeKey).ToList();
        var stored = await db.AppSettings.AsNoTracking()
            .Where(s => keys.Contains(s.NormalizedKey))
            .ToDictionaryAsync(s => s.NormalizedKey, s => s.Value, cancellationToken)
            .ConfigureAwait(false);
        var logo = await db.BrandLogos.AsNoTracking()
            .Where(l => l.Id == BrandLogo.SingletonId)
            .Select(l => new { l.Sha256, l.Width, l.Height })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var name = AppBranding.NormalizeName(stored.GetValueOrDefault(AppSetting.NormalizeKey(BrandingSettingKeys.Name)), out _);
        var showName = BrandingSettingKeys.ParseBool(stored.GetValueOrDefault(AppSetting.NormalizeKey(BrandingSettingKeys.ShowNameWithLogo)), true);
        var isCustom = !string.IsNullOrEmpty(name);
        return new AppBranding(
            isCustom ? name! : AppBranding.DefaultName,
            isCustom,
            showName,
            logo is null ? null : new BrandLogoReference(BrandLogoReference.VersionOf(logo.Sha256), logo.Width, logo.Height));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Branding could not be read; the default name is shown for now")]
    private partial void LogLoadFailed(Exception exception);

    private sealed record CacheEntry(AppBranding Branding, DateTimeOffset ExpiresAt);
}
