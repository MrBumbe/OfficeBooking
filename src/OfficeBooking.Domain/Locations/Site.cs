using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>A physical location (campus/office) with its own time zone. Root of the location hierarchy.</summary>
public sealed class Site : SoftDeletableEntity, IAudited
{
    public const int NameMaxLength = 100;
    public const int CodeMaxLength = 20;
    public const int TimeZoneIdMaxLength = 64;
    public const int AddressMaxLength = 300;
    public const int ExternalIdMaxLength = 100;

    private Site()
    {
        Name = null!;
        Code = null!;
        TimeZoneId = null!;
    }

    public string Name { get; private set; }

    /// <summary>Short code, unique across sites, stored upper case (e.g. <c>ALPHA</c>).</summary>
    public string Code { get; private set; }

    /// <summary>IANA time zone id (e.g. <c>Europe/Stockholm</c>). All local booking times are interpreted in this zone.</summary>
    public string TimeZoneId { get; private set; }

    public string? Address { get; private set; }

    /// <summary>Identifier in an external system (future integrations).</summary>
    public string? ExternalId { get; private set; }

    public static Site Create(string name, string code, string timeZoneId, string? address = null, string? externalId = null)
    {
        var site = new Site();
        site.Update(name, code, timeZoneId, address);
        site.ExternalId = Guard.Optional(externalId, nameof(ExternalId), ExternalIdMaxLength);
        return site;
    }

    public void Update(string name, string code, string timeZoneId, string? address)
    {
        Name = Guard.Required(name, nameof(Name), NameMaxLength);
        Code = LocationCode.Normalize(code, nameof(Code), CodeMaxLength);
        TimeZoneId = ValidateTimeZone(timeZoneId);
        Address = Guard.Optional(address, nameof(Address), AddressMaxLength);
    }

    /// <summary>Resolves <see cref="TimeZoneId"/> to a <see cref="TimeZoneInfo"/>.</summary>
    public TimeZoneInfo GetTimeZone() => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    private static string ValidateTimeZone(string? timeZoneId)
    {
        var id = Guard.Required(timeZoneId, nameof(TimeZoneId), TimeZoneIdMaxLength);
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) || !zone.HasIanaId)
        {
            throw new DomainValidationException(
                "TimeZoneId.Invalid", $"'{id}' is not a known IANA time zone id (e.g. Europe/Stockholm).");
        }

        return id;
    }
}
