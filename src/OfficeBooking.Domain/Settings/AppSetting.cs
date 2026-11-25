using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Settings;

/// <summary>Runtime-configurable key/value setting (e.g. <c>Logging:RetentionDays</c>), edited by Global Admins.</summary>
public sealed class AppSetting : IAudited
{
    public const int KeyMaxLength = 128;
    public const int ValueMaxLength = 4000;
    public const int DescriptionMaxLength = 500;

    private AppSetting()
    {
        Key = null!;
        NormalizedKey = null!;
        Value = null!;
    }

    /// <summary>Primary key, configuration-style path (<c>Section:Name</c>).</summary>
    public string Key { get; private set; }

    /// <summary>Upper-case invariant <see cref="Key"/>; unique, so keys differing only in case are rejected (ADR-019).</summary>
    public string NormalizedKey { get; private set; }

    public string Value { get; private set; }

    public string? Description { get; private set; }

    public DateTimeOffset ModifiedAt { get; private set; }

    public string? ModifiedBy { get; private set; }

    public static AppSetting Create(string key, string value, string? description, DateTimeOffset now, string? modifiedBy = null)
    {
        var trimmedKey = Guard.Required(key, nameof(Key), KeyMaxLength);
        var setting = new AppSetting
        {
            Key = trimmedKey,
            NormalizedKey = NormalizeKey(trimmedKey),
            Description = Guard.Optional(description, nameof(Description), DescriptionMaxLength),
        };
        setting.SetValue(value, now, modifiedBy);
        return setting;
    }

    /// <summary>Normalizes a key for comparison with <see cref="NormalizedKey"/>.</summary>
    public static string NormalizeKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Trim().ToUpperInvariant();
    }

    public void SetValue(string value, DateTimeOffset now, string? modifiedBy)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > ValueMaxLength)
        {
            throw new DomainValidationException("Value.TooLong", $"Value must be at most {ValueMaxLength} characters.");
        }

        Value = value;
        ModifiedAt = now.ToUniversalTime();
        ModifiedBy = modifiedBy;
    }
}
