namespace OfficeBooking.Domain.Locations;

/// <summary>How desk shapes on a floor plan are filled with their status colour (per-site setting, T17g).</summary>
public enum PlanDeskFill
{
    /// <summary>Status colour over the drawing with a clear border – the plan stays readable (default).</summary>
    Translucent = 0,

    /// <summary>Opaque status colour.</summary>
    Solid = 1,
}
