namespace OfficeBooking.Domain.Common;

/// <summary>Argument checks that throw <see cref="DomainValidationException"/>.</summary>
public static class Guard
{
    /// <summary>Trims <paramref name="value"/> and ensures it is non-empty and at most <paramref name="maxLength"/> characters.</summary>
    public static string Required(string? value, string field, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainValidationException($"{field}.Required", $"{field} is required.");
        }

        return MaxLength(trimmed, field, maxLength);
    }

    /// <summary>Trims <paramref name="value"/>; returns <c>null</c> for null/whitespace; enforces the maximum length.</summary>
    public static string? Optional(string? value, string field, int maxLength)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : MaxLength(trimmed, field, maxLength);
    }

    public static Guid NotEmpty(Guid value, string field)
    {
        if (value == Guid.Empty)
        {
            throw new DomainValidationException($"{field}.Required", $"{field} is required.");
        }

        return value;
    }

    public static int Range(int value, string field, int min, int max)
    {
        if (value < min || value > max)
        {
            throw new DomainValidationException($"{field}.OutOfRange", $"{field} must be between {min} and {max}.");
        }

        return value;
    }

    private static string MaxLength(string value, string field, int maxLength)
    {
        if (value.Length > maxLength)
        {
            throw new DomainValidationException($"{field}.TooLong", $"{field} must be at most {maxLength} characters.");
        }

        return value;
    }
}
