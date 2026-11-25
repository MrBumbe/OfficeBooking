using System.Globalization;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace OfficeBooking.Application.Common.Persistence;

/// <summary>
/// Round-trips the provider-specific optimistic concurrency token (ADR-019: <c>xmin</c>/<see cref="uint"/> on
/// PostgreSQL, <c>rowversion</c>/<see cref="byte"/>[] on SQL Server) as an opaque string, so edit forms can carry the
/// version they were rendered from and a stale save fails with <c>DbUpdateConcurrencyException</c>.
/// </summary>
public static class RowVersions
{
    /// <summary>Name of the shadow property holding the row version (configured by the provider's model customizer).</summary>
    public const string PropertyName = "RowVersion";

    /// <summary>The entity's current row version as an opaque token (empty when the model has none).</summary>
    public static string Get(EntityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var property = entry.Metadata.FindProperty(PropertyName);
        if (property is null)
        {
            return string.Empty;
        }

        return entry.Property(PropertyName).CurrentValue switch
        {
            uint value => value.ToString(CultureInfo.InvariantCulture),
            byte[] bytes => Convert.ToBase64String(bytes),
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Makes the next save check against <paramref name="token"/> (from <see cref="Get"/>). Returns <c>false</c> when
    /// the token is missing or malformed – treat that as a conflict.
    /// </summary>
    public static bool TrySetOriginal(EntityEntry entry, string? token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var property = entry.Metadata.FindProperty(PropertyName);
        if (property is null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        object? value = null;
        if (property.ClrType == typeof(uint) && uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            value = number;
        }
        else if (property.ClrType == typeof(byte[]))
        {
            var buffer = new byte[token.Length];
            if (Convert.TryFromBase64String(token, buffer, out var written))
            {
                value = buffer[..written];
            }
        }

        if (value is null)
        {
            return false;
        }

        entry.Property(PropertyName).OriginalValue = value;
        return true;
    }
}
