using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Reports;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Finds the site an audited entity belongs to (<c>audit_entries.site_id</c>, used to scope the audit viewer per site).
/// Floors, areas, bookings and floor plans only reference their parent (area → floor → building → site, booking → desk,
/// plan → floor, plan area → plan, desk equipment → desk), so the hierarchy is walked: first through the entities the
/// context tracks (also ones added or deleted in this save), then with one database query per missing level.
/// </summary>
/// <remarks>Usage: <see cref="Collect"/> all entries, <see cref="Load"/>/<see cref="LoadAsync"/>, then <see cref="Resolve"/>.</remarks>
internal sealed class AuditSiteResolver
{
    private readonly Dictionary<Guid, Guid> _buildingSite = [];
    private readonly Dictionary<Guid, Guid> _floorBuilding = [];
    private readonly Dictionary<Guid, Guid> _deskSite = [];
    private readonly Dictionary<Guid, Guid> _planFloor = [];

    // Loaded from the database (parent chain not tracked).
    private readonly Dictionary<Guid, Guid> _floorSite = [];
    private readonly Dictionary<Guid, Guid> _planSite = [];

    private readonly HashSet<Guid> _missingBuildings = [];
    private readonly HashSet<Guid> _missingFloors = [];
    private readonly HashSet<Guid> _missingDesks = [];
    private readonly HashSet<Guid> _missingPlans = [];

    public AuditSiteResolver(DbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries())
        {
            switch (entry.Entity)
            {
                case Building b:
                    _buildingSite[b.Id] = b.SiteId;
                    break;
                case Floor f:
                    _floorBuilding[f.Id] = f.BuildingId;
                    break;
                case Desk d:
                    _deskSite[d.Id] = d.SiteId;
                    break;
                case FloorPlan p:
                    _planFloor[p.Id] = p.FloorId;
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>First pass: records which parents are neither tracked nor loaded yet.</summary>
    public void Collect(IEnumerable<EntityEntry> entries)
    {
        foreach (var entry in entries)
        {
            _ = Resolve(entry);
        }
    }

    public void Load(AppDbContext db)
    {
        Fill(_buildingSite, _missingBuildings, ids => BuildingSites(db, ids).ToList());
        Fill(_floorSite, _missingFloors, ids => FloorSites(db, ids).ToList());
        Fill(_deskSite, _missingDesks, ids => DeskSites(db, ids).ToList());
        Fill(_planSite, _missingPlans, ids => PlanSites(db, ids).ToList());
    }

    public async Task LoadAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        await FillAsync(_buildingSite, _missingBuildings, ids => BuildingSites(db, ids).ToListAsync(cancellationToken)).ConfigureAwait(false);
        await FillAsync(_floorSite, _missingFloors, ids => FloorSites(db, ids).ToListAsync(cancellationToken)).ConfigureAwait(false);
        await FillAsync(_deskSite, _missingDesks, ids => DeskSites(db, ids).ToListAsync(cancellationToken)).ConfigureAwait(false);
        await FillAsync(_planSite, _missingPlans, ids => PlanSites(db, ids).ToListAsync(cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>The site of the entity, or <c>null</c> for global entities (e.g. app settings, global default policy).</summary>
    public Guid? Resolve(EntityEntry entry) => entry.Entity switch
    {
        Site site => site.Id,
        Building building => building.SiteId,
        Desk desk => desk.SiteId,
        Floor floor => SiteOfBuilding(floor.BuildingId),
        Area area => SiteOfFloor(area.FloorId),
        Booking booking => SiteOfDesk(booking.DeskId),
        UserRoleAssignment assignment => assignment.SiteId,
        RoleGroupMapping mapping => mapping.SiteId,
        SiteAccessGrant grant => grant.SiteId,
        Team team => team.SiteId,
        TeamMember member => member.SiteId,
        BookingPolicy policy => policy.SiteId,
        FloorPlan plan => SiteOfFloor(plan.FloorId),
        FloorPlanDesk placement => SiteOfDesk(placement.DeskId),
        FloorPlanArea shape => SiteOfPlan(shape.FloorPlanId),
        EquipmentTag tag => tag.SiteId,
        DeskEquipment equipment => SiteOfDesk(equipment.DeskId),
        ReportSubscription subscription => subscription.SiteId,
        SiteHolidayOptOut optOut => optOut.SiteId,
        SiteClosureDay closure => closure.SiteId,
        _ => null,
    };

    private Guid? SiteOfBuilding(Guid buildingId) => Lookup(_buildingSite, _missingBuildings, buildingId);

    private Guid? SiteOfDesk(Guid deskId) => Lookup(_deskSite, _missingDesks, deskId);

    private Guid? SiteOfPlan(Guid planId) =>
        _planFloor.TryGetValue(planId, out var floorId) ? SiteOfFloor(floorId) : Lookup(_planSite, _missingPlans, planId);

    private Guid? SiteOfFloor(Guid floorId)
    {
        if (_floorBuilding.TryGetValue(floorId, out var buildingId))
        {
            return SiteOfBuilding(buildingId);
        }

        return Lookup(_floorSite, _missingFloors, floorId);
    }

    private static Guid? Lookup(Dictionary<Guid, Guid> known, HashSet<Guid> missing, Guid id)
    {
        if (known.TryGetValue(id, out var siteId))
        {
            return siteId;
        }

        missing.Add(id);
        return null;
    }

    private static void Fill(Dictionary<Guid, Guid> target, HashSet<Guid> missing, Func<Guid[], List<SiteLink>> query)
    {
        if (missing.Count > 0)
        {
            AddAll(target, query([.. missing]));
            missing.Clear();
        }
    }

    private static async Task FillAsync(Dictionary<Guid, Guid> target, HashSet<Guid> missing, Func<Guid[], Task<List<SiteLink>>> query)
    {
        if (missing.Count > 0)
        {
            AddAll(target, await query([.. missing]).ConfigureAwait(false));
            missing.Clear();
        }
    }

    private static void AddAll(Dictionary<Guid, Guid> target, List<SiteLink> links)
    {
        foreach (var link in links)
        {
            target[link.Id] = link.SiteId;
        }
    }

    private static IQueryable<SiteLink> BuildingSites(AppDbContext db, Guid[] ids) =>
        db.Buildings.AsNoTracking().Where(b => ids.Contains(b.Id)).Select(b => new SiteLink(b.Id, b.SiteId));

    private static IQueryable<SiteLink> FloorSites(AppDbContext db, Guid[] ids) =>
        from f in db.Floors.AsNoTracking()
        join b in db.Buildings.AsNoTracking() on f.BuildingId equals b.Id
        where ids.Contains(f.Id)
        select new SiteLink(f.Id, b.SiteId);

    private static IQueryable<SiteLink> DeskSites(AppDbContext db, Guid[] ids) =>
        db.Desks.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new SiteLink(d.Id, d.SiteId));

    private static IQueryable<SiteLink> PlanSites(AppDbContext db, Guid[] ids) =>
        from p in db.FloorPlans.AsNoTracking()
        join f in db.Floors.AsNoTracking() on p.FloorId equals f.Id
        join b in db.Buildings.AsNoTracking() on f.BuildingId equals b.Id
        where ids.Contains(p.Id)
        select new SiteLink(p.Id, b.SiteId);

    private sealed record SiteLink(Guid Id, Guid SiteId);
}
