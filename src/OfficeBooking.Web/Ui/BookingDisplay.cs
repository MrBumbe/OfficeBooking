using System.Globalization;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Web.Ui;

/// <summary>Shared texts and formatting for the booking pages (T15/T16). Times are always in the site's local time.</summary>
public static class BookingDisplay
{
    /// <summary>"Thu 26 Nov 2026, 08:00–17:00" (site local time).</summary>
    public static string FormatSlot(DateTime startLocal, DateTime endLocal) =>
        startLocal.Date == endLocal.Date
            ? string.Create(CultureInfo.InvariantCulture, $"{startLocal:ddd d MMM yyyy}, {startLocal:HH:mm}–{endLocal:HH:mm}")
            : string.Create(CultureInfo.InvariantCulture, $"{startLocal:ddd d MMM yyyy HH:mm} – {endLocal:ddd d MMM yyyy HH:mm}");

    /// <summary>"Thu 26 Nov 2026" (site local time).</summary>
    public static string FormatDate(DateTime local) => local.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>"08:00–17:00" (site local time).</summary>
    public static string FormatTimes(DateTime startLocal, DateTime endLocal) =>
        string.Create(CultureInfo.InvariantCulture, $"{startLocal:HH:mm}–{endLocal:HH:mm}");

    /// <summary>"Mon 1 Dec" – a day in a list of days (multi-day booking, T17p).</summary>
    public static string FormatDay(DateOnly date) => date.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    /// <summary>
    /// "Tomorrow", "In 3 days", "Yesterday", "5 days ago" – shown next to a day that is not today (T38), so a remembered
    /// day is not mistaken for today; <c>null</c> for today.
    /// </summary>
    public static string? RelativeDay(DateOnly date, DateOnly today) => (date.DayNumber - today.DayNumber) switch
    {
        0 => null,
        1 => "Tomorrow",
        -1 => "Yesterday",
        > 1 and var days => string.Create(CultureInfo.InvariantCulture, $"In {days} days"),
        var days => string.Create(CultureInfo.InvariantCulture, $"{-days} days ago"),
    };

    public static string SlotLabel(BookingSlot slot) => slot switch
    {
        BookingSlot.FullDay => "Full day",
        BookingSlot.Morning => "Morning",
        BookingSlot.Afternoon => "Afternoon",
        _ => "Custom time",
    };

    public static string StateLabel(MyBookingState state) => state switch
    {
        MyBookingState.Upcoming => "Upcoming",
        MyBookingState.InProgress => "In progress",
        MyBookingState.Cancelled => "Cancelled",
        MyBookingState.Completed => "Completed",
        _ => "No-show",
    };

    /// <summary>Bootstrap badge colour class for a booking state (the label is always shown too).</summary>
    public static string StateBadge(MyBookingState state) => state switch
    {
        MyBookingState.Upcoming => "text-bg-primary",
        MyBookingState.InProgress => "text-bg-success",
        MyBookingState.Cancelled => "text-bg-secondary",
        MyBookingState.NoShow => "text-bg-warning",
        _ => "text-bg-light border",
    };

    /// <summary>
    /// Toast for a failed booking command: overlaps and a missing holiday confirmation (T33) are warnings ("Desk already
    /// booked …"), everything else is an error with the service's message.
    /// </summary>
    public static void AddFailure(this ITempDataDictionary tempData, BookingResult result)
    {
        ArgumentNullException.ThrowIfNull(tempData);
        ArgumentNullException.ThrowIfNull(result);
        tempData.AddStatusMessage(
            result.Outcome is BookingOutcome.Conflict or BookingOutcome.HolidayNotConfirmed ? StatusLevel.Warning : StatusLevel.Danger,
            result.Message!);
    }

    /// <summary>
    /// One toast for a batch of booking commands (T17p): <paramref name="successText"/> when something succeeded, then the
    /// failures grouped by reason ("Not booked: Desk already booked for the selected time. (Wed 3 Dec, Thu 4 Dec)").
    /// Success when nothing failed, warning when some failed, error when nothing succeeded.
    /// </summary>
    public static void AddBatchOutcome(
        this ITempDataDictionary tempData, string? successText, string failurePrefix, IReadOnlyList<(string Item, BookingResult Result)> failures)
    {
        ArgumentNullException.ThrowIfNull(tempData);
        ArgumentNullException.ThrowIfNull(failures);
        if (failures.Count == 0)
        {
            tempData.AddStatusMessage(StatusLevel.Success, successText ?? "Done.");
            return;
        }

        var reasons = string.Join(" ", failures
            .GroupBy(f => f.Result.Message ?? "Failed.")
            .Select(g => $"{g.Key} ({string.Join(", ", g.Select(f => f.Item))})"));
        var text = $"{failurePrefix}: {reasons}";
        tempData.AddStatusMessage(
            successText is null ? StatusLevel.Danger : StatusLevel.Warning,
            successText is null ? text : $"{successText} {text}");
    }
}
