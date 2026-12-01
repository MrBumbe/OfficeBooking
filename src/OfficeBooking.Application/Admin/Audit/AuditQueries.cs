using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Admin.Audit;

/// <summary>
/// Read side of the audit log viewer (T19, ADR-039). Global Admins see every entry; Site Admins only entries whose
/// <c>site_id</c> is a site they administer (entries without a site – users, global policy, settings, Global Admin
/// groups – are global and hidden from them); everybody else is forbidden.
/// </summary>
public interface IAuditQueries
{
    /// <summary>One page of entries matching <paramref name="search"/>, newest first.</summary>
    Task<AdminResult<PagedResult<AuditListItem>>> SearchAsync(AuditSearch search, CancellationToken cancellationToken = default);

    /// <summary>One entry with its old/new values and related entries; <c>Forbidden</c> outside the viewer's scope.</summary>
    Task<AdminResult<AuditDetails>> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Sites the viewer may filter on (all sites for Global Admins, administered sites for Site Admins).</summary>
    Task<IReadOnlyList<SiteOption>> ListFilterSitesAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAuditQueries"/>
public sealed partial class AuditQueries(IAppDbContext db, IAccessScope scope, ILogger<AuditQueries> logger) : IAuditQueries
{
    public const int PageSize = 50;

    /// <summary>Maximum related entries (same request) shown on the detail page.</summary>
    public const int RelatedLimit = 100;

    /// <summary>Longest accepted user / entity id / correlation id criterion.</summary>
    public const int MaxCriterionLength = 200;

    private const string Module = "Admin";

    public async Task<AdminResult<PagedResult<AuditListItem>>> SearchAsync(AuditSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("SearchAudit");
            return AdminResult<PagedResult<AuditListItem>>.From(AdminResult.Forbidden());
        }

        if (search.From is { } from && search.To is { } to && to < from)
        {
            return AdminResult<PagedResult<AuditListItem>>.From(
                AdminResult.Invalid(nameof(AuditSearch.To), "The end date must be on or after the start date."));
        }

        var entries = Filter(Visible(), search);

        var total = await entries.CountAsync(cancellationToken).ConfigureAwait(false);
        var pages = total == 0 ? 1 : (total + PageSize - 1) / PageSize;
        var page = Math.Clamp(search.Page, 1, pages);

        var rows = await entries
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var items = await ToListItemsAsync(rows, cancellationToken).ConfigureAwait(false);
        return AdminResult<PagedResult<AuditListItem>>.Ok(new PagedResult<AuditListItem>(items, page, PageSize, total));
    }

    public async Task<AdminResult<AuditDetails>> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!scope.IsSiteOrGlobalAdmin())
        {
            LogForbidden("ViewAudit");
            return AdminResult<AuditDetails>.From(AdminResult.Forbidden());
        }

        var entry = await db.AuditEntries.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return AdminResult<AuditDetails>.From(AdminResult.NotFound());
        }

        // The site of the stored entry decides – never a value from the request.
        if (!scope.IsGlobalAdmin && (entry.SiteId is not { } siteId || !scope.CanAdministerSite(siteId)))
        {
            LogForbidden("ViewAudit");
            return AdminResult<AuditDetails>.From(AdminResult.Forbidden());
        }

        List<AuditEntry> related = [];
        var relatedTotal = 0;
        if (!string.IsNullOrEmpty(entry.CorrelationId))
        {
            var sameRequest = Visible().Where(e => e.CorrelationId == entry.CorrelationId);
            relatedTotal = await sameRequest.CountAsync(cancellationToken).ConfigureAwait(false);
            related = await sameRequest
                .OrderBy(e => e.Timestamp).ThenBy(e => e.Id)
                .Take(RelatedLimit)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        // One label/site lookup for the entry and its related entries.
        var items = await ToListItemsAsync([entry, .. related.Where(r => r.Id != entry.Id)], cancellationToken).ConfigureAwait(false);
        var self = items[0];
        var relatedIds = related.Select(r => r.Id).ToHashSet();
        var relatedItems = items.Where(i => relatedIds.Contains(i.Id)).OrderBy(i => i.Timestamp).ThenBy(i => i.Id).ToList();

        return AdminResult<AuditDetails>.Ok(new AuditDetails(
            entry.Id,
            entry.Timestamp,
            entry.Username,
            entry.UserId,
            entry.EntityType,
            entry.EntityId,
            self.EntityLabel,
            entry.Action,
            entry.SiteId,
            self.SiteName,
            entry.CorrelationId,
            AuditValues.Compare(entry.OldValues, entry.NewValues),
            relatedItems,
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
    private IQueryable<AuditEntry> Visible()
    {
        var entries = db.AuditEntries.AsNoTracking();
        if (scope.IsGlobalAdmin)
        {
            return entries;
        }

        return entries.Where(e => e.SiteId != null).WhereAdministrable(scope, e => e.SiteId!.Value);
    }

    private static IQueryable<AuditEntry> Filter(IQueryable<AuditEntry> entries, AuditSearch search)
    {
        if (AuditEntityTypes.Normalize(search.EntityType) is { } entityType)
        {
            entries = entries.Where(e => e.EntityType == entityType);
        }

        if (Criterion(search.EntityId) is { } entityId)
        {
            // Ids are stored in their invariant form (Guid "D" format, lower case).
            var normalizedId = Guid.TryParse(entityId, out var guid) ? guid.ToString() : entityId;
            entries = entries.Where(e => e.EntityId == normalizedId);
        }

        if (Criterion(search.User) is { } user)
        {
            var upper = user.ToUpperInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // ToUpper() is translated to SQL – culture overloads are not.
            entries = entries.Where(e => e.Username.ToUpper().Contains(upper));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (search.From is { } from)
        {
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            entries = entries.Where(e => e.Timestamp >= start);
        }

        if (search.To is { } to)
        {
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            entries = entries.Where(e => e.Timestamp < end);
        }

        if (AuditActionNames.Normalize(search.Action) is { } action)
        {
            entries = entries.Where(e => e.Action == action);
        }

        if (search.WithoutSite)
        {
            entries = entries.Where(e => e.SiteId == null);
        }
        else if (search.SiteId is { } siteId)
        {
            entries = entries.Where(e => e.SiteId == siteId);
        }

        if (Criterion(search.CorrelationId) is { } correlationId)
        {
            entries = entries.Where(e => e.CorrelationId == correlationId);
        }

        return entries;
    }

    private async Task<List<AuditListItem>> ToListItemsAsync(List<AuditEntry> entries, CancellationToken cancellationToken)
    {
        var siteIds = entries.Where(e => e.SiteId != null).Select(e => e.SiteId!.Value).Distinct().ToList();
        var siteNames = siteIds.Count == 0
            ? []
            : await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken).ConfigureAwait(false);

        var labels = await LoadLabelsAsync(entries, cancellationToken).ConfigureAwait(false);

        return [.. entries.Select(e => new AuditListItem(
            e.Id,
            e.Timestamp,
            e.Username,
            e.EntityType,
            e.EntityId,
            labels.GetValueOrDefault((e.EntityType, e.EntityId)) ?? AuditValues.StoredLabel(e.OldValues, e.NewValues),
            e.Action,
            e.SiteId,
            e.SiteId is { } siteId ? siteNames.GetValueOrDefault(siteId) : null,
            AuditValues.PropertyNames(e.OldValues, e.NewValues),
            e.CorrelationId))];
    }

    /// <summary>Current readable names of the entries' entities, one query per entity type present.</summary>
    private async Task<Dictionary<(string Type, string Id), string>> LoadLabelsAsync(List<AuditEntry> entries, CancellationToken cancellationToken)
    {
        var labels = new Dictionary<(string Type, string Id), string>();
        foreach (var group in entries.GroupBy(e => e.EntityType, StringComparer.Ordinal))
        {
            var ids = group.Select(e => Guid.TryParse(e.EntityId, out var id) ? id : (Guid?)null)
                .Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            var found = await LabelsOfTypeAsync(group.Key, ids, cancellationToken).ConfigureAwait(false);
            foreach (var (id, label) in found)
            {
                labels[(group.Key, id.ToString())] = label;
            }
        }

        return labels;
    }

    private async Task<List<(Guid Id, string Label)>> LabelsOfTypeAsync(string entityType, List<Guid> ids, CancellationToken ct)
    {
        switch (entityType)
        {
            case nameof(Site):
            case AuditEntityTypes.Report: // entity id = the report's site
                return Pairs(await db.Sites.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Label = x.Name }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Label));
            case nameof(Building):
                return Pairs(await db.Buildings.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Label = x.Name }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Label));
            case nameof(Floor):
                return Pairs(await db.Floors.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, x.Name, Building = db.Buildings.Where(b => b.Id == x.BuildingId).Select(b => b.Name).FirstOrDefault() })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Building is null ? x.Name : $"{x.Name}, {x.Building}"));
            case nameof(Area):
                return Pairs(await db.Areas.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Label = x.Name }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Label));
            case nameof(Desk):
                return Pairs(await db.Desks.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Label = x.Code }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Label));
            case nameof(Booking):
                return Pairs(await db.Bookings.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new
                    {
                        x.Id,
                        Desk = db.Desks.Where(d => d.Id == x.DeskId).Select(d => d.Code).FirstOrDefault(),
                        User = db.Users.Where(u => u.Id == x.UserId).Select(u => u.DomainUsername).FirstOrDefault(),
                    })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"{x.Desk ?? "?"} · {x.User ?? "?"}"));
            case nameof(User):
                return Pairs(await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Label = x.DomainUsername }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Label));
            case nameof(UserRoleAssignment):
                return Pairs(await db.UserRoleAssignments.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, x.Role, User = db.Users.Where(u => u.Id == x.UserId).Select(u => u.DomainUsername).FirstOrDefault() })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"{x.User ?? "?"} · {x.Role}"));
            case nameof(RoleGroupMapping):
                return Pairs(await db.RoleGroupMappings.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, x.GroupName, x.Role }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"{x.GroupName} · {x.Role}"));
            case nameof(BookingPolicy):
                return Pairs(await db.BookingPolicies.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Site = db.Sites.Where(s => s.Id == x.SiteId).Select(s => s.Name).FirstOrDefault() })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Site is null ? "Global default" : $"Policy of {x.Site}"));
            case nameof(FloorPlan):
                return Pairs(await db.FloorPlans.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Floor = db.Floors.Where(f => f.Id == x.FloorId).Select(f => f.Name).FirstOrDefault() })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"Plan of {x.Floor ?? "?"}"));
            case nameof(FloorPlanDesk):
                return Pairs(await db.FloorPlanDesks.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Desk = db.Desks.Where(d => d.Id == x.DeskId).Select(d => d.Code).FirstOrDefault() })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"Desk {x.Desk ?? "?"} on plan"));
            case nameof(FloorPlanArea):
                return Pairs(await db.FloorPlanAreas.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Area = db.Areas.Where(a => a.Id == x.AreaId).Select(a => a.Name).FirstOrDefault() })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"Area {x.Area ?? "?"} on plan"));
            case nameof(EquipmentTag):
                return Pairs(await db.EquipmentTags.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, Label = x.Name }).ToListAsync(ct).ConfigureAwait(false), x => (x.Id, x.Label));
            case nameof(DeskEquipment):
                return Pairs(await db.DeskEquipment.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new
                    {
                        x.Id,
                        Desk = db.Desks.Where(d => d.Id == x.DeskId).Select(d => d.Code).FirstOrDefault(),
                        Tag = db.EquipmentTags.Where(t => t.Id == x.EquipmentTagId).Select(t => t.Name).FirstOrDefault(),
                    })
                    .ToListAsync(ct).ConfigureAwait(false), x => (x.Id, $"{x.Desk ?? "?"} · {x.Tag ?? "?"}"));
            default:
                return [];
        }

        static List<(Guid Id, string Label)> Pairs<T>(List<T> rows, Func<T, (Guid Id, string Label)> map) => [.. rows.Select(map)];
    }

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

    private void LogForbidden(string action)
    {
        using var _ = logger.BeginOperation(Module, action);
        LogAccessDenied(action);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audit log access denied: {AdminAction}")]
    private partial void LogAccessDenied(string adminAction);
}
