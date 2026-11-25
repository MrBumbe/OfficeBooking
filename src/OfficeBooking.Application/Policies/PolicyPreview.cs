using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Policies;

/// <summary>One bookable slot of the preview date, in site local time and UTC.</summary>
/// <param name="Slot">Slot kind. For <see cref="BookingSlot.Custom"/> the times are the allowed range (workday hours).</param>
/// <param name="LocalStart">Start in site local time.</param>
/// <param name="LocalEnd">End in site local time.</param>
/// <param name="StartUtc">Resolved UTC start (<c>null</c> when the time does not exist on that date, e.g. DST gap).</param>
/// <param name="EndUtc">Resolved UTC end.</param>
/// <param name="Problems">Rules of the policy itself that reject this slot (e.g. full day longer than max duration).</param>
public sealed record PolicyPreviewSlot(
    BookingSlot Slot,
    TimeOnly LocalStart,
    TimeOnly LocalEnd,
    DateTimeOffset? StartUtc,
    DateTimeOffset? EndUtc,
    IReadOnlyList<string> Problems);

/// <summary>What a policy means for a site right now: the bookable date window and the slots of a sample date.</summary>
/// <param name="TodayLocal">Today in the site's time zone.</param>
/// <param name="LastBookableDate">Last date that can be booked (today + max days ahead).</param>
/// <param name="SampleDate">Next bookable date (tomorrow or later; today when only today can be booked), or <c>null</c> if none.</param>
/// <param name="Slots">Slots offered on <paramref name="SampleDate"/> (empty when it is <c>null</c>).</param>
public sealed record PolicyPreview(
    DateOnly TodayLocal,
    DateOnly LastBookableDate,
    DateOnly? SampleDate,
    IReadOnlyList<PolicyPreviewSlot> Slots)
{
    /// <summary>
    /// Builds the preview by running <see cref="BookingPolicy.Evaluate"/> for every allowed slot, so it shows exactly
    /// what booking validation will do (incl. DST conversion). Per-user limits are ignored (no user context).
    /// </summary>
    public static PolicyPreview Build(BookingPolicy policy, TimeZoneInfo siteTimeZone, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(siteTimeZone);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, siteTimeZone).DateTime);
        var last = today.AddDays(policy.MaxDaysAhead);
        var sample = FindSampleDate(policy, today, last);
        if (sample is null)
        {
            return new(today, last, null, []);
        }

        var date = sample.Value;
        var requests = new List<BookingRequest>();
        if (policy.IsSlotAllowed(BookingSlot.FullDay))
        {
            requests.Add(BookingRequest.FullDay(date));
        }

        if (policy.IsSlotAllowed(BookingSlot.Morning))
        {
            requests.Add(BookingRequest.Morning(date));
            requests.Add(BookingRequest.Afternoon(date));
        }

        if (policy.IsSlotAllowed(BookingSlot.Custom))
        {
            requests.Add(BookingRequest.Custom(date, policy.WorkdayStart, policy.WorkdayEnd));
        }

        var slots = requests.Select(request =>
        {
            var evaluation = policy.Evaluate(request, siteTimeZone, nowUtc, activeBookingsForUser: 0);
            var (start, end) = LocalTimes(policy, request);

            // A custom booking may be shorter than the workday, so "longer than max duration" is not a problem there.
            var problems = evaluation.Violations
                .Where(v => !(request.Slot == BookingSlot.Custom && v.Code == PolicyViolationCode.DurationTooLong))
                .Select(v => v.Message)
                .ToList();
            return new PolicyPreviewSlot(request.Slot, start, end, evaluation.StartUtc, evaluation.EndUtc, problems);
        }).ToList();

        return new(today, last, date, slots);
    }

    private static DateOnly? FindSampleDate(BookingPolicy policy, DateOnly today, DateOnly last)
    {
        var first = policy.MaxDaysAhead == 0 ? today : today.AddDays(1);
        for (var date = first; date <= last; date = date.AddDays(1))
        {
            if (policy.AllowWeekends || date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                return date;
            }
        }

        return null;
    }

    private static (TimeOnly Start, TimeOnly End) LocalTimes(BookingPolicy policy, BookingRequest request) => request.Slot switch
    {
        BookingSlot.Morning => (policy.WorkdayStart, policy.HalfDaySplit),
        BookingSlot.Afternoon => (policy.HalfDaySplit, policy.WorkdayEnd),
        _ => (policy.WorkdayStart, policy.WorkdayEnd),
    };
}
