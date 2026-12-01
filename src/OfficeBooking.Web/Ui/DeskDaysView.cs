using OfficeBooking.Application.Bookings;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// Model of <c>_DeskDays</c> (T17p). <c>Prefix</c> keeps element ids unique; <c>CanBookForOthers</c> keeps days on which the
/// user has another desk pickable (a manager may book them for a colleague or guest).
/// </summary>
public sealed record DeskDaysView(DeskDays Days, string Prefix, bool CanBookForOthers);
