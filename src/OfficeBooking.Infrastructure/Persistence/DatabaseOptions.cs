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

    /// <summary>
    /// Create missing first-run reference data (global default booking policy) in the background after startup, in
    /// every environment (<see cref="ReferenceDataJob"/>, T24).
    /// </summary>
    public bool EnsureReferenceData { get; set; } = true;

    /// <summary>Wait between attempts when the database cannot be reached.</summary>
    public TimeSpan ReferenceDataRetryDelay { get; set; } = TimeSpan.FromMinutes(1);

    public int ReferenceDataMaxAttempts { get; set; } = 10;
}

/// <summary>Supported values of <see cref="DatabaseOptions.Provider"/>.</summary>
public static class DatabaseProviders
{
    public const string PostgreSql = "PostgreSql";
}
