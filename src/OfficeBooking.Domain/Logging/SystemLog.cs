namespace OfficeBooking.Domain.Logging;

/// <summary>A structured log event written by the PostgreSQL log sink (ADR-009); shown in the System Logs portal.</summary>
public sealed class SystemLog
{
    public const int LevelMaxLength = 16;
    public const int ModuleMaxLength = 64;
    public const int ActionMaxLength = 128;
    public const int UsernameMaxLength = 256;
    public const int CorrelationIdMaxLength = 128;
    public const int RequestPathMaxLength = 2048;

    /// <summary>Database-generated sequence (high-volume, append-only table).</summary>
    public long Id { get; private set; }

    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Information, Warning, Error, Critical (Serilog level name).</summary>
    public required string Level { get; init; }

    /// <summary>Rendered message.</summary>
    public required string Message { get; init; }

    public string? MessageTemplate { get; init; }

    public string? Module { get; init; }

    public string? Action { get; init; }

    public string? Username { get; init; }

    public Guid? SiteId { get; init; }

    /// <summary>Exception type and message.</summary>
    public string? Exception { get; init; }

    public string? StackTrace { get; init; }

    public string? CorrelationId { get; init; }

    public string? RequestPath { get; init; }

    /// <summary>Remaining structured properties as JSON (jsonb).</summary>
    public string? Properties { get; init; }
}
