using System.Globalization;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// The day (and, from "Book a desk", the slot) the user last picked on "Book a desk" or "Occupancy" (T38, ADR-074). It is
/// kept in the functional cookie <see cref="CookieName"/> together with the site-local day it was picked on, and only
/// counts on that same day: coming back to either page without a date in the query shows the picked day again, and the
/// next day both pages start on today again – also when a browser restores its session cookies.
/// </summary>
public sealed record RememberedDay(DateOnly Date, BookingSlot? Slot, TimeOnly? Start, TimeOnly? End, DateOnly PickedOn)
{
    /// <summary>Cookie name (functional, not personal data: a date, a slot and the day it was picked).</summary>
    public const string CookieName = "ob.lastDay";

    private const char Separator = '|';

    /// <summary>The remembered day when it was picked on <paramref name="today"/> (the shown site's today), else <c>null</c>.</summary>
    public static RememberedDay? Read(HttpRequest request, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Parse(request.Cookies[CookieName]) is { } day && day.PickedOn == today ? day : null;
    }

    /// <summary>Stores <paramref name="day"/> unless the cookie already holds it. Kept for a day at most (the browser's copy).</summary>
    public static void Write(HttpContext context, RememberedDay day)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(day);
        var value = day.Format();
        if (context.Request.Cookies[CookieName] == value)
        {
            return;
        }

        context.Response.Cookies.Append(CookieName, value, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromDays(1),
        });
    }

    /// <summary>The slot stored with a day picked on the occupancy page: the one still remembered from "Book a desk", if any.</summary>
    public static RememberedDay KeepingSlot(DateOnly date, DateOnly today, RememberedDay? current) =>
        new(date, current?.Slot, current?.Start, current?.End, today);

    /// <summary>Cookie value: <c>date|slot|start|end|pickedOn</c> (ISO date, slot name, HH:mm; empty parts allowed).</summary>
    public string Format() => string.Join(Separator,
        Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Slot?.ToString() ?? "",
        Slot == BookingSlot.Custom ? Start?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "" : "",
        Slot == BookingSlot.Custom ? End?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "" : "",
        PickedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Reads a cookie value; anything malformed is ignored (<c>null</c>), a bad slot only drops the slot.</summary>
    public static RememberedDay? Parse(string? value)
    {
        var parts = value?.Split(Separator);
        if (parts is not { Length: 5 } || !TryDate(parts[0], out var date) || !TryDate(parts[4], out var pickedOn))
        {
            return null;
        }

        BookingSlot? slot = Enum.TryParse<BookingSlot>(parts[1], out var parsed) && Enum.IsDefined(parsed)
            && !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? parsed
            : null;
        TimeOnly? start = null;
        TimeOnly? end = null;
        if (slot == BookingSlot.Custom)
        {
            if (!TryTime(parts[2], out var from) || !TryTime(parts[3], out var to))
            {
                slot = null;
            }
            else
            {
                start = from;
                end = to;
            }
        }

        return new RememberedDay(date, slot, start, end, pickedOn);
    }

    private static bool TryDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryTime(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
}
