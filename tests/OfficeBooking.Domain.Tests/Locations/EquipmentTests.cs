using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Domain.Tests.Locations;

/// <summary>Equipment tags and desk notes (T17f).</summary>
public class EquipmentTests
{
    private static readonly Guid SiteId = Guid.CreateVersion7();

    [Fact]
    public void EquipmentTag_Create_TrimsName_AndKeepsSortOrder()
    {
        var tag = EquipmentTag.Create(SiteId, "  Dual monitors ", 3);

        Assert.Equal(SiteId, tag.SiteId);
        Assert.Equal("Dual monitors", tag.Name);
        Assert.Equal(3, tag.SortOrder);
        Assert.True(tag.IsActive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EquipmentTag_RequiresName(string name)
    {
        var ex = Assert.Throws<DomainValidationException>(() => EquipmentTag.Create(SiteId, name));
        Assert.Equal("Name.Required", ex.Code);
    }

    [Fact]
    public void EquipmentTag_RejectsTooLongName_AndEmptySite()
    {
        Assert.Throws<DomainValidationException>(() => EquipmentTag.Create(SiteId, new string('x', EquipmentTag.NameMaxLength + 1)));
        Assert.Throws<DomainValidationException>(() => EquipmentTag.Create(Guid.Empty, "Monitor"));
        Assert.Equal(EquipmentTag.NameMaxLength, EquipmentTag.Create(SiteId, new string('x', EquipmentTag.NameMaxLength)).Name.Length);
    }

    [Fact]
    public void DeskEquipment_RequiresDeskAndTag()
    {
        Assert.Throws<DomainValidationException>(() => DeskEquipment.Create(Guid.Empty, Guid.CreateVersion7()));
        Assert.Throws<DomainValidationException>(() => DeskEquipment.Create(Guid.CreateVersion7(), Guid.Empty));
    }

    [Fact]
    public void Desk_SetNote_TrimsNormalizesLineBreaks_AndEmptyClears()
    {
        var desk = Desk.Create(SiteId, Guid.CreateVersion7(), "A01");
        Assert.Null(desk.Note);

        desk.SetNote("  Window seat\r\nQuiet zone  ");
        Assert.Equal("Window seat\nQuiet zone", desk.Note);

        desk.SetNote("   ");
        Assert.Null(desk.Note);
    }

    [Fact]
    public void Desk_SetNote_RejectsTooLongNote()
    {
        var desk = Desk.Create(SiteId, Guid.CreateVersion7(), "A01");

        var ex = Assert.Throws<DomainValidationException>(() => desk.SetNote(new string('n', Desk.NoteMaxLength + 1)));
        Assert.StartsWith("Note.", ex.Code, StringComparison.Ordinal);
    }
}
