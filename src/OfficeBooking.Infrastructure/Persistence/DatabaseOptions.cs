namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>Configuration section <c>Database</c>.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Database provider (ADR-019). Only <see cref="DatabaseProviders.PostgreSql"/> is implemented.</summary>
    public string Provider { get; set; } = DatabaseProviders.PostgreSql;

    /// <summary>Apply pending EF Core migrations at startup (Development/Testing; Production uses a migration bundle, ADR-014).</summary>
    public bool MigrateAtStartup { get; set; }

    /// <summary>Insert fictional sites, desks and test users into an empty database. Development/Testing only.</summary>
    public bool SeedDevData { get; set; }
}

/// <summary>Supported values of <see cref="DatabaseOptions.Provider"/>.</summary>
public static class DatabaseProviders
{
    public const string PostgreSql = "PostgreSql";
}
