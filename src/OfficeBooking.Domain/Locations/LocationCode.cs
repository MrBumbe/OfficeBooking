using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>Normalization of short codes (site codes, desk codes): trimmed, upper case, no whitespace.</summary>
public static class LocationCode
{
    public static string Normalize(string? code, string field, int maxLength)
    {
        var value = Guard.Required(code, field, maxLength).ToUpperInvariant();
        if (value.Any(char.IsWhiteSpace))
        {
            throw new DomainValidationException($"{field}.Invalid", $"{field} must not contain whitespace.");
        }

        return value;
    }
}
