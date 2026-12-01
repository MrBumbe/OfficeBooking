using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Application.Tests.Bookings;

/// <summary>How who booked a desk is shown (ADR-036, guests: ADR-048).</summary>
public class BookerLabelTests
{
    [Fact]
    public void OrdinaryBooking_IsTheDisplayName_EvenForManagers()
    {
        Assert.Equal("Jane Doe", BookedByVisibility.Label("Jane Doe", null, null, includeHost: true));
    }

    [Fact]
    public void GuestBooking_ShowsGuestAndCompany()
    {
        Assert.Equal("Guest: John Doe (Example Corp)", BookedByVisibility.Label("Jane Doe", "John Doe", "Example Corp", includeHost: false));
    }

    [Fact]
    public void GuestBooking_WithoutCompany_ShowsGuestOnly()
    {
        Assert.Equal("Guest: John Doe", BookedByVisibility.Label("Jane Doe", "John Doe", null, includeHost: false));
    }

    [Fact]
    public void GuestBooking_ForManagers_AddsTheHost()
    {
        Assert.Equal("Guest: John Doe – host Jane Doe", BookedByVisibility.Label("Jane Doe", "John Doe", null, includeHost: true));
    }
}
