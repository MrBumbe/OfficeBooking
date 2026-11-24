namespace OfficeBooking.Domain.Policies;

/// <summary>Booking modes a policy allows (flags, stored as an integer).</summary>
[Flags]
public enum BookingModes
{
    None = 0,

    /// <summary>Whole workday (workday start → workday end).</summary>
    FullDay = 1,

    /// <summary>Morning (workday start → half-day split) or afternoon (split → workday end).</summary>
    HalfDay = 2,

    /// <summary>User-chosen start/end within workday hours.</summary>
    Custom = 4,

    All = FullDay | HalfDay | Custom,
}

/// <summary>The kind of time slot a user asks for.</summary>
public enum BookingSlot
{
    FullDay = 0,
    Morning = 1,
    Afternoon = 2,
    Custom = 3,
}
