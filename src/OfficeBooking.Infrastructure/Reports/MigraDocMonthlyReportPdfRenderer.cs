using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Reports;
using PdfSharp.Fonts;

namespace OfficeBooking.Infrastructure.Reports;

/// <summary>
/// Monthly report as PDF with PDFsharp/MigraDoc 6.2 (MIT, T29, ADR-055): A4 portrait, tables only, server-side. Fonts
/// come from Windows (<see cref="GlobalFontSettings.UseWindowsFontsUnderWindows"/>) – the app runs on IIS.
/// </summary>
public sealed class MigraDocMonthlyReportPdfRenderer : IMonthlyReportPdfRenderer
{
    public const string FontName = "Arial";

    private const string TableStyle = "Table";
    private const string NoteStyle = "Note";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Color HeaderShade = new(0xFF, 0xE9, 0xEC, 0xEF);
    private static readonly Color MutedText = new(0xFF, 0x5C, 0x63, 0x6A);
    private static readonly Color Border = new(0xFF, 0xC8, 0xCD, 0xD2);

    public byte[] Render(MonthlyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        EnsureFonts();

        var document = CreateDocument(report);
        var section = document.AddSection();
        SetUpPage(section);
        AddFooter(section, report);
        AddHeader(section, report);
        if (report.Overview is not null)
        {
            AddOverview(section, report);
        }

        if (report.Attendance is not null)
        {
            AddAttendance(section, report, report.Attendance);
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>
    /// Windows fonts for the PDFsharp Core build, set once per process (PDFsharp refuses a change after the first read).
    /// A font resolver set elsewhere wins.
    /// </summary>
    private static void EnsureFonts() => _ = FontsReady.Value;

    private static readonly Lazy<bool> FontsReady = new(() =>
    {
        if (GlobalFontSettings.FontResolver is null && OperatingSystem.IsWindows())
        {
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        }

        return true;
    });

    private static void SetUpPage(Section section)
    {
        // MigraDoc 6: the document's DefaultPageSetup is read-only; each section gets its own copy.
        var setup = section.Document!.DefaultPageSetup.Clone();
        setup.PageFormat = PageFormat.A4;
        setup.PageWidth = Unit.Empty;
        setup.PageHeight = Unit.Empty;
        setup.TopMargin = Unit.FromCentimeter(1.6);
        setup.BottomMargin = Unit.FromCentimeter(1.8);
        setup.LeftMargin = Unit.FromCentimeter(1.8);
        setup.RightMargin = Unit.FromCentimeter(1.8);
        setup.FooterDistance = Unit.FromCentimeter(0.8);
        section.PageSetup = setup;
    }

    private static Document CreateDocument(MonthlyReport report)
    {
        var document = new Document();
        document.Info.Title = $"Monthly report {report.SiteName} {MonthLabel(report.Month)}";
        document.Info.Subject = "Desk booking monthly report";
        document.Info.Author = "OfficeBooking";

        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = FontName;
        normal.Font.Size = 9;

        var heading1 = document.Styles[StyleNames.Heading1]!;
        heading1.Font.Size = 18;
        heading1.Font.Bold = true;
        heading1.ParagraphFormat.SpaceAfter = Unit.FromPoint(2);

        var heading2 = document.Styles[StyleNames.Heading2]!;
        heading2.Font.Size = 13;
        heading2.Font.Bold = true;
        heading2.ParagraphFormat.SpaceBefore = Unit.FromPoint(14);
        heading2.ParagraphFormat.SpaceAfter = Unit.FromPoint(4);
        heading2.ParagraphFormat.KeepWithNext = true;

        var heading3 = document.Styles[StyleNames.Heading3]!;
        heading3.Font.Size = 10.5;
        heading3.Font.Bold = true;
        heading3.ParagraphFormat.SpaceBefore = Unit.FromPoint(10);
        heading3.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);
        heading3.ParagraphFormat.KeepWithNext = true;

        var table = document.Styles.AddStyle(TableStyle, StyleNames.Normal);
        table.Font.Size = 8.5;

        var note = document.Styles.AddStyle(NoteStyle, StyleNames.Normal);
        note.Font.Size = 8.5;
        note.Font.Color = MutedText;
        note.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);
        return document;
    }

    private static void AddFooter(Section section, MonthlyReport report)
    {
        var footer = section.Footers.Primary.AddParagraph();
        footer.Style = NoteStyle;
        footer.AddText($"{report.SiteName} · {MonthLabel(report.Month)}");
        if (report.ContainsPersonalData)
        {
            footer.AddText(" · Contains personal data");
        }

        footer.AddTab();
        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();
        footer.Format.TabStops.AddTabStop(Unit.FromCentimeter(17.4), TabAlignment.Right);
    }

    private static void AddHeader(Section section, MonthlyReport report)
    {
        section.AddParagraph("Monthly report", StyleNames.Heading1);
        var subtitle = section.AddParagraph();
        subtitle.Format.Font.Size = 12;
        subtitle.Format.SpaceAfter = Unit.FromPoint(6);
        subtitle.AddFormattedText(report.SiteName, TextFormat.Bold);
        subtitle.AddText($" · {MonthLabel(report.Month)}");

        Note(section, $"Period {Date(report.From)} – {Date(report.To)}. Generated {report.GeneratedAt.ToString("d MMM yyyy HH:mm", Inv)} " +
                      $"(site time) by {report.GeneratedBy}.");
        if (report.IsIncomplete)
        {
            Note(section, "The month is not over yet: the figures count the bookings made so far.");
        }

        if (report.ContainsPersonalData)
        {
            Note(section, "Contains personal data (names and usernames). Store and share it only as your organisation's rules allow.");
        }
    }

    private static void AddOverview(Section section, MonthlyReport report)
    {
        var o = report.Overview!;
        section.AddParagraph("Overview", StyleNames.Heading2);
        var openDays = o.Days.Count(d => d.IsOpen);

        var kpis = NewTable(section, L(6.5), R(3));
        Row(kpis, "Bookings", Num(o.Bookings));
        Row(kpis, "Cancelled bookings", Num(o.CancelledBookings));
        Row(kpis, "Guest bookings", Num(o.GuestBookings));
        Row(kpis, "Active users", Num(o.ActiveUsers));
        Row(kpis, "Open days", Num(openDays));
        Row(kpis, "Average occupancy (open days)", Pct(o.AveragePercent));
        Row(kpis, "Busiest day", o.Peak is { } peak ? $"{Date(peak.Date)} · {Pct(peak.Percent)}" : "–");

        if (o.Utilization.Count > 0)
        {
            section.AddParagraph("Utilization per floor", StyleNames.Heading3);
            var table = NewTable(section, L(7.4), R(2), R(2.6), R(2.7), R(2.7));
            Header(table, "Floor", "Desks", "Bookings", "Average", "Busiest day");
            foreach (var u in o.Utilization)
            {
                Row(table, u.IsActive ? u.Name : $"{u.Name} (inactive)", Num(u.Desks), Num(u.Bookings), Pct(u.AveragePercent), Pct(u.PeakPercent));
            }
        }

        if (o.TopDesks.Count > 0)
        {
            section.AddParagraph("Most used desks", StyleNames.Heading3);
            var table = NewTable(section, L(3.4), L(8.6), R(2.7), R(2.7));
            Header(table, "Desk", "Location", "Days used", "Bookings");
            foreach (var d in o.TopDesks)
            {
                Row(table, d.Name is null ? d.Code : $"{d.Code} {d.Name}", d.Location, Num(d.DaysUsed), Num(d.Bookings));
            }
        }

        if (o.TopUsers.Count > 0)
        {
            section.AddParagraph("Most active users", StyleNames.Heading3);
            var table = NewTable(section, L(6.2), L(5.8), R(2.7), R(2.7));
            Header(table, "Name", "Username", "Bookings", "Days booked");
            foreach (var u in o.TopUsers)
            {
                Row(table, u.DisplayName, report.UsernameOf(u.UserId), Num(u.Bookings), Num(u.DaysBooked));
            }
        }

        section.AddParagraph("Occupancy per day", StyleNames.Heading3);
        var days = NewTable(section, L(3.4), L(3), R(3), R(4), R(4));
        Header(days, "Date", "Weekday", "Bookings", "Occupied / desks", "Occupancy");
        foreach (var day in o.Days)
        {
            var row = Row(days, Date(day.Date), day.Date.DayOfWeek.ToString()[..3], Num(day.Bookings),
                $"{Num(day.Occupied)} / {Num(day.Capacity)}", day.IsOpen ? Pct(day.Percent) : "closed");
            if (!day.IsOpen)
            {
                row.Format.Font.Color = MutedText;
            }
        }
    }

    private static void AddAttendance(Section section, MonthlyReport report, AttendanceReport a)
    {
        section.AddParagraph("Attendance", StyleNames.Heading2);
        Note(section, a.SiteWide
            ? "Booked days on the site's open days: everyone who booked, and every team member."
            : "Booked days on the site's open days: the members of your teams.");

        var t = a.Total;
        var summary = NewTable(section, L(6.5), R(3));
        Row(summary, "People listed", Num(t.People));
        Row(summary, "Open days", Num(a.OpenDays));
        Row(summary, "Booked days per person", t.AverageDays.ToString("0.0", Inv));
        Row(summary, "Attendance", Pct(t.Percent));
        Row(summary, $"Few booked days (under {AttendanceQueries.FewPercent} %)", Num(t.Few));
        Row(summary, "No booked day", Num(t.None));

        if (a.Teams.Count > 0)
        {
            section.AddParagraph("Teams", StyleNames.Heading3);
            var table = NewTable(section, L(4.6), L(4.2), R(1.8), R(2), R(1.8), R(1.5), R(1.5));
            Header(table, "Team", "Group manager", "People", "Days/person", "Attendance", "Few", "None");
            foreach (var team in a.Teams)
            {
                Row(table, team.Name ?? "", team.ManagerName ?? "", Num(team.People), team.AverageDays.ToString("0.0", Inv),
                    Pct(team.Percent), Num(team.Few), Num(team.None));
            }
        }

        section.AddParagraph("People", StyleNames.Heading3);
        if (a.People.Count == 0)
        {
            Note(section, "Nobody to list for this month.");
        }
        else
        {
            var table = NewTable(section, L(4.2), L(5), L(3.8), R(1.2), R(1.5), L(1.7));
            Header(table, "Name", "Username", "Teams", "Days", "Share", "Level");
            foreach (var p in a.People)
            {
                var row = Row(table, p.IsActive ? p.DisplayName : $"{p.DisplayName} (inactive)", report.UsernameOf(p.UserId),
                    string.Join(", ", p.Teams), Num(p.Days), Pct(p.Percent), MonthlyReportCsv.LevelName(p.Level));
                if (p.Level != AttendanceLevel.Normal)
                {
                    row.Cells[5].Format.Font.Bold = true;
                }
            }
        }

        if (a.UnresolvedGroups.Count > 0)
        {
            Note(section, $"Members of these AD groups could not be resolved and are missing: {string.Join(", ", a.UnresolvedGroups)}.");
        }
    }

    private static (double Width, bool Right) L(double widthCm) => (widthCm, false);

    private static (double Width, bool Right) R(double widthCm) => (widthCm, true);

    /// <summary>A table with the given columns (width in cm; <c>Right</c> = right-aligned numbers).</summary>
    private static Table NewTable(Section section, params (double Width, bool Right)[] columns)
    {
        var table = section.AddTable();
        table.Style = TableStyle;
        table.Borders.Color = Border;
        table.Borders.Width = 0.4;
        table.TopPadding = Unit.FromPoint(1.5);
        table.BottomPadding = Unit.FromPoint(1.5);
        table.LeftPadding = Unit.FromPoint(3);
        table.RightPadding = Unit.FromPoint(3);
        foreach (var (width, right) in columns)
        {
            var column = table.AddColumn(Unit.FromCentimeter(width));
            if (right)
            {
                column.Format.Alignment = ParagraphAlignment.Right;
            }
        }

        return table;
    }

    private static void Header(Table table, params string[] cells)
    {
        var row = Row(table, cells);
        row.HeadingFormat = true;
        row.Shading.Color = HeaderShade;
        row.Format.Font.Bold = true;
    }

    private static Row Row(Table table, params string[] cells)
    {
        var row = table.AddRow();
        for (var i = 0; i < cells.Length; i++)
        {
            row.Cells[i].AddParagraph(cells[i]);
        }

        return row;
    }

    private static void Note(Section section, string text) => section.AddParagraph(text, NoteStyle);

    private static string MonthLabel(DateOnly month) => month.ToString("MMMM yyyy", Inv);

    private static string Date(DateOnly date) => date.ToString("d MMM yyyy", Inv);

    private static string Num(int value) => value.ToString(Inv);

    private static string Pct(int value) => $"{value.ToString(Inv)} %";
}
