using System.ComponentModel.DataAnnotations;
using System.Globalization;
using OfficeBooking.Application.Admin.Policies;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Web.Pages.Admin.Policies;

/// <summary>Booking policy form (global default and site override). The domain validates the combination server side.</summary>
public sealed class PolicyForm
{
    [Display(Name = "Full day")]
    public bool AllowFullDay { get; set; }

    [Display(Name = "Half day (morning / afternoon)")]
    public bool AllowHalfDay { get; set; }

    [Display(Name = "Custom times")]
    public bool AllowCustom { get; set; }

    [Required(ErrorMessage = "Enter the workday start.")]
    [Display(Name = "Workday starts")]
    public TimeOnly? WorkdayStart { get; set; }

    [Required(ErrorMessage = "Enter the workday end.")]
    [Display(Name = "Workday ends")]
    public TimeOnly? WorkdayEnd { get; set; }

    [Required(ErrorMessage = "Enter the time that splits morning and afternoon.")]
    [Display(Name = "Half-day split")]
    public TimeOnly? HalfDaySplit { get; set; }

    [Required(ErrorMessage = "Enter how many days ahead bookings can be made.")]
    [Range(0, BookingPolicySettings.MaxDaysAheadLimit)]
    [Display(Name = "Book up to (days ahead)")]
    public int? MaxDaysAhead { get; set; }

    [Range(1, 24 * 60, ErrorMessage = "Max duration must be between 1 and 1440 minutes (24 hours).")]
    [Display(Name = "Max booking length (minutes)")]
    public int? MaxDurationMinutes { get; set; }

    [Range(1, BookingPolicySettings.MaxActiveBookingsLimit)]
    [Display(Name = "Max upcoming bookings per user")]
    public int? MaxActiveBookings { get; set; }

    [Display(Name = "Allow weekend bookings")]
    public bool AllowWeekends { get; set; }

    [Range(0, PolicyInput.MaxMinutes, ErrorMessage = "Cancellation notice must be between 0 and 43200 minutes (30 days).")]
    [Display(Name = "Cancellation notice (minutes)")]
    public int? CancellationCutoffMinutes { get; set; }

    public static PolicyForm From(BookingPolicySettings settings)
    {
        var input = PolicyInput.From(settings);
        return new PolicyForm
        {
            AllowFullDay = input.AllowFullDay,
            AllowHalfDay = input.AllowHalfDay,
            AllowCustom = input.AllowCustom,
            WorkdayStart = input.WorkdayStart,
            WorkdayEnd = input.WorkdayEnd,
            HalfDaySplit = input.HalfDaySplit,
            MaxDaysAhead = input.MaxDaysAhead,
            MaxDurationMinutes = input.MaxDurationMinutes,
            MaxActiveBookings = input.MaxActiveBookings,
            AllowWeekends = input.AllowWeekends,
            CancellationCutoffMinutes = input.CancellationCutoffMinutes,
        };
    }

    public PolicyInput ToInput() => new(
        AllowFullDay, AllowHalfDay, AllowCustom, WorkdayStart, WorkdayEnd, HalfDaySplit, MaxDaysAhead,
        MaxDurationMinutes, MaxActiveBookings, AllowWeekends, CancellationCutoffMinutes);
}

/// <summary>Human-readable texts for policy settings (overview, summaries, preview).</summary>
public static class PolicyText
{
    public static string Modes(BookingModes modes)
    {
        var parts = new List<string>(3);
        if (modes.HasFlag(BookingModes.FullDay))
        {
            parts.Add("Full day");
        }

        if (modes.HasFlag(BookingModes.HalfDay))
        {
            parts.Add("Half day");
        }

        if (modes.HasFlag(BookingModes.Custom))
        {
            parts.Add("Custom");
        }

        return parts.Count == 0 ? "None" : string.Join(", ", parts);
    }

    public static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>UTC time of day, with a day offset (e.g. <c>00:00 +1d</c>) when it falls on another date than <paramref name="localDate"/>.</summary>
    public static string UtcTime(DateTimeOffset utc, DateOnly localDate)
    {
        var days = DateOnly.FromDateTime(utc.UtcDateTime).DayNumber - localDate.DayNumber;
        var time = utc.ToString("HH:mm", CultureInfo.InvariantCulture);
        return days == 0 ? time : $"{time} {days:+0;-0}d";
    }

    public static string Hours(BookingPolicySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return $"{Time(settings.WorkdayStart)}–{Time(settings.WorkdayEnd)}";
    }

    public static string DaysAhead(int days) => days switch
    {
        0 => "Today only",
        1 => "1 day ahead",
        _ => $"{days} days ahead",
    };

    /// <summary>E.g. <c>4 h</c>, <c>1 h 30 min</c>, <c>45 min</c>, <c>2 days</c>; <paramref name="none"/> for <c>null</c>.</summary>
    public static string Duration(TimeSpan? duration, string none)
    {
        if (duration is not { } value)
        {
            return none;
        }

        if (value == TimeSpan.Zero)
        {
            return "0 min";
        }

        if (value.TotalDays >= 1 && value.Hours == 0 && value.Minutes == 0)
        {
            var days = (int)value.TotalDays;
            return days == 1 ? "1 day" : $"{days} days";
        }

        var hours = (int)value.TotalHours;
        return (hours, value.Minutes) switch
        {
            (0, var m) => $"{m} min",
            (var h, 0) => $"{h} h",
            var (h, m) => $"{h} h {m} min",
        };
    }

    public static string Slot(BookingSlot slot) => slot switch
    {
        BookingSlot.FullDay => "Full day",
        BookingSlot.Morning => "Morning",
        BookingSlot.Afternoon => "Afternoon",
        BookingSlot.Custom => "Custom (any time within)",
        _ => slot.ToString(),
    };

    public static string Source(PolicySource source) => source switch
    {
        PolicySource.SiteOverride => "Site policy",
        PolicySource.GlobalDefault => "Global default",
        PolicySource.BuiltInDefault => "Built-in default",
        _ => source.ToString(),
    };
}
