using System.Text;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Infrastructure.Reports;
using PdfSharp.Pdf.IO;

namespace OfficeBooking.Integration.Tests.Reports;

/// <summary>PDF rendering of the monthly report with PDFsharp/MigraDoc (T29, ADR-055) – no database needed.</summary>
[Trait("Category", "Integration")]
public class MonthlyReportPdfTests
{
    private static readonly DateOnly March = new(2027, 3, 1);
    private static readonly DateOnly MarchEnd = new(2027, 3, 31);

    [Fact]
    public void Render_FullReport_IsAReadablePdfWithTitleAndSeveralPages()
    {
        var people = Enumerable.Range(1, 150)
            .Select(i => new AttendancePerson(Guid.CreateVersion7(), $"Person {i:000}", i % 10 != 0, i % 3 == 0 ? ["Sales", "Project"] : ["Sales"],
                [i % 20], i % 20, i % 20 * 100 / 23, AttendanceQueries.LevelOf(i % 20, 23)))
            .ToList();
        var report = Report(Overview(), Attendance(people), people.ToDictionary(p => p.UserId, p => "DOMAIN\\p" + p.DisplayName[^3..]));

        var bytes = new MigraDocMonthlyReportPdfRenderer().Render(report);

        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        using var stream = new MemoryStream(bytes);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.True(pdf.PageCount >= 4, $"expected the 150 people to take several pages, got {pdf.PageCount}");
        Assert.Equal("Monthly report Site Älvsjö March 2027", pdf.Info.Title);
    }

    [Fact]
    public void Render_OverviewOnly_And_EmptyAttendance_Work()
    {
        var renderer = new MigraDocMonthlyReportPdfRenderer();

        var overviewOnly = renderer.Render(Report(Overview(), null, []));
        var emptyAttendance = renderer.Render(Report(null, Attendance([]), []));

        Assert.Equal("%PDF-", Encoding.ASCII.GetString(overviewOnly, 0, 5));
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(emptyAttendance, 0, 5));
    }

    private static MonthlyReport Report(DashboardReport? overview, AttendanceReport? attendance, Dictionary<Guid, string> usernames) =>
        new(Guid.CreateVersion7(), "Site Älvsjö", March, March, MarchEnd, new DateOnly(2027, 3, 15),
            new DateTimeOffset(2027, 3, 15, 10, 0, 0, TimeSpan.FromHours(1)), "DOMAIN\\jdoe", overview, attendance, usernames);

    private static DashboardReport Overview()
    {
        var days = Enumerable.Range(0, 31)
            .Select(i => March.AddDays(i))
            .Select(d => new DashboardDay(d, d.Day % 7, d.Day % 5, 10, d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)))
            .ToList();
        return new DashboardReport(Guid.CreateVersion7(), "Site Älvsjö", 1, March, MarchEnd, new DateOnly(2027, 3, 15),
            120, 4, 6, 25, 31, days[3], days,
            [new DashboardDesk(Guid.CreateVersion7(), "1N01", "Window", "HQ · Floor 1", 12, 14)],
            [new DashboardUser(Guid.CreateVersion7(), "Jane Doe", 9, 9)],
            [new DashboardUtilization(Guid.CreateVersion7(), "HQ · Floor 1", true, 10, 120, 31, 70)]);
    }

    private static AttendanceReport Attendance(List<AttendancePerson> people)
    {
        var total = new AttendanceGroup(null, null, null, people.Count, people.Sum(p => p.Days), 4.2, 18, [18], 30, 8);
        var teams = new List<AttendanceGroup> { new(Guid.CreateVersion7(), "Sales", "Jane Doe", people.Count, 600, 4.0, 17, [17], 30, 8) };
        return new AttendanceReport(Guid.CreateVersion7(), "Site Älvsjö", true, null, null, March, MarchEnd, new DateOnly(2027, 3, 15),
            23, 12, [new AttendanceMonth(2027, 3, March, MarchEnd, 23)], teams, people, total, ["OB-Unresolved"]);
    }
}
