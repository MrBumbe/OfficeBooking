using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Logging;

namespace OfficeBooking.Application.Admin.Logs;

/// <summary>
/// Read side of the System Logs portal (T18, ADR-037). Global Admins see every entry; Site Admins only entries tagged with
/// a site they administer (entries without a site are global and hidden from them); everybody else is forbidden.
/// </summary>
public interface ISystemLogQueries
{
    /// <summary>One page of entries matching <paramref name="search"/>, newest first.</summary>
    Task<AdminResult<PagedResult<SystemLogListItem>>> SearchAsync(SystemLogSearch search, CancellationToken cancellationToken = default);

    /// <summary>One entry with its related entries; <c>Forbidden</c> when the entry is outside the viewer's scope.</summary>
    Task<AdminResult<SystemLogDetails>> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Sites the viewer may filter on (all sites for Global Admins, administered sites for Site Admins).</summary>
    Task<IReadOnlyList<SiteOption>> ListFilterSitesAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISystemLogQueries"/>
public sealed partial class SystemLogQueries(IAppDbContext db, IAccessScope scope, ILogger<SystemLogQueries> logger) : ISystemLogQueries
{
    public const int PageSize = 50;

    /// <summary>Characters of the message shown in the list.</summary>
    public const int ListMessageLength = 300;

    /// <summary>Maximum related entries shown on the detail page.</summary>
    public const int RelatedLimit = 100;

    /// <summary>Longest accepted free-text / user / module / correlation id criterion.</summary>
    public const int MaxCriterionLength = 200;

    private const string Module = "Admin";

    public async Task<AdminResult<PagedResult<SystemLogListItem>>> SearchAsync(SystemLogSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("SearchLogs");
            return AdminResult<PagedResult<SystemLogListItem>>.From(AdminResult.Forbidden());
        }

        if (search.From is { } from && search.To is { } to && to < from)
        {
            return AdminResult<PagedResult<SystemLogListItem>>.From(
                AdminResult.Invalid(nameof(SystemLogSearch.To), "The end date must be on or after the start date."));
        }

        var logs = Filter(Visible(), search);

        var total = await logs.CountAsync(cancellationToken).ConfigureAwait(false);
        var pages = total == 0 ? 1 : (total + PageSize - 1) / PageSize;
        var page = Math.Clamp(search.Page, 1, pages);

        var items = await logs
            .OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.Id)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(ToListItem())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return AdminResult<PagedResult<SystemLogListItem>>.Ok(new PagedResult<SystemLogListItem>(items, page, PageSize, total));
    }

    public async Task<AdminResult<SystemLogDetails>> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("ViewLog");
            return AdminResult<SystemLogDetails>.From(AdminResult.Forbidden());
        }

        var entry = await db.SystemLogs.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return AdminResult<SystemLogDetails>.From(AdminResult.NotFound());
        }

        // The site of the stored entry decides – never a value from the request.
        if (!scope.IsGlobalAdmin && (entry.SiteId is not { } siteId || !scope.CanAdministerSite(siteId)))
        {
            LogForbidden("ViewLog");
            return AdminResult<SystemLogDetails>.From(AdminResult.Forbidden());
        }

        var siteName = entry.SiteId is { } entrySite
            ? await db.Sites.AsNoTracking().Where(s => s.Id == entrySite).Select(s => s.Name).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;

        IReadOnlyList<SystemLogListItem> related = [];
        var relatedTotal = 0;
        if (!string.IsNullOrEmpty(entry.CorrelationId))
        {
            var sameRequest = Visible().Where(l => l.CorrelationId == entry.CorrelationId);
            relatedTotal = await sameRequest.CountAsync(cancellationToken).ConfigureAwait(false);
            related = await sameRequest
                .OrderBy(l => l.Timestamp).ThenBy(l => l.Id)
                .Take(RelatedLimit)
                .Select(ToListItem())
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return AdminResult<SystemLogDetails>.Ok(new SystemLogDetails(
            entry.Id,
            entry.Timestamp,
            entry.Level,
            entry.Message,
            entry.MessageTemplate,
            entry.Module,
            entry.Action,
            entry.Username,
            entry.SiteId,
            siteName,
            entry.Exception,
            entry.StackTrace,
            entry.CorrelationId,
            entry.RequestPath,
            IndentJson(entry.Properties),
            related,
            relatedTotal));
    }

    public async Task<IReadOnlyList<SiteOption>> ListFilterSitesAsync(CancellationToken cancellationToken = default)
    {
        if (!scope.IsSiteOrGlobalAdmin())
        {
            return [];
        }

        return await db.Sites.AsNoTracking()
            .WhereAdministrable(scope, s => s.Id)
            .OrderBy(s => s.Name)
            .Select(s => new SiteOption(s.Id, s.Name, s.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Entries the viewer may see: everything for Global Admins, entries of administered sites for Site Admins.</summary>
    private IQueryable<SystemLog> Visible()
    {
        var logs = db.SystemLogs.AsNoTracking();
        if (scope.IsGlobalAdmin)
        {
            return logs;
        }

        return logs.Where(l => l.SiteId != null).WhereAdministrable(scope, l => l.SiteId!.Value);
    }

    private static IQueryable<SystemLog> Filter(IQueryable<SystemLog> logs, SystemLogSearch search)
    {
        if (Criterion(search.User) is { } user)
        {
            var upper = user.ToUpperInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // ToUpper()/ToLower() are translated to SQL – culture overloads are not.
            logs = logs.Where(l => l.Username != null && l.Username.ToUpper().Contains(upper));
        }

        if (search.From is { } from)
        {
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            logs = logs.Where(l => l.Timestamp >= start);
        }

        if (search.To is { } to)
        {
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            logs = logs.Where(l => l.Timestamp < end);
        }

        if (SystemLogLevels.AtLeast(search.MinimumLevel) is { } levels)
        {
            var levelList = levels.ToList();
            logs = logs.Where(l => levelList.Contains(l.Level));
        }

        if (search.WithoutSite)
        {
            logs = logs.Where(l => l.SiteId == null);
        }
        else if (search.SiteId is { } siteId)
        {
            logs = logs.Where(l => l.SiteId == siteId);
        }

        if (Criterion(search.Module) is { } module)
        {
            var lower = module.ToLowerInvariant();
            logs = logs.Where(l => l.Module != null && l.Module.ToLower() == lower);
        }

        if (Criterion(search.Text) is { } text)
        {
            var lower = text.ToLowerInvariant();
            logs = logs.Where(l => l.Message.ToLower().Contains(lower)
                                   || (l.Exception != null && l.Exception.ToLower().Contains(lower))
                                   || (l.RequestPath != null && l.RequestPath.ToLower().Contains(lower)));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (Criterion(search.CorrelationId) is { } correlationId)
        {
            logs = logs.Where(l => l.CorrelationId == correlationId);
        }

        return logs;
    }

    private Expression<Func<SystemLog, SystemLogListItem>> ToListItem() => l => new SystemLogListItem(
        l.Id,
        l.Timestamp,
        l.Level,
        l.Message.Length > ListMessageLength ? l.Message.Substring(0, ListMessageLength) : l.Message,
        l.Module,
        l.Action,
        l.Username,
        l.SiteId,
        db.Sites.Where(s => s.Id == l.SiteId).Select(s => s.Name).FirstOrDefault(),
        l.Exception != null,
        l.CorrelationId);

    /// <summary>Trimmed, length-limited criterion; <c>null</c> when empty.</summary>
    private static string? Criterion(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > MaxCriterionLength ? trimmed[..MaxCriterionLength] : trimmed;
    }

    private static string? IndentJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.EnumerateObject().Any())
            {
                return null;
            }

            return JsonSerializer.Serialize(document.RootElement, IndentedJson);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private void LogForbidden(string action)
    {
        using var _ = logger.BeginOperation(Module, action);
        LogAccessDenied(action);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "System log access denied: {AdminAction}")]
    private partial void LogAccessDenied(string adminAction);
}
