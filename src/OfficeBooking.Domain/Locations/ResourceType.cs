namespace OfficeBooking.Domain.Locations;

/// <summary>Kind of bookable resource. Only desks are bookable in v1; meeting rooms are prepared.</summary>
public enum ResourceType
{
    Desk = 0,
    MeetingRoom = 1,
}
