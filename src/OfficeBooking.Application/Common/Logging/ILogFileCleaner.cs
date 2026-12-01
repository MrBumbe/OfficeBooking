namespace OfficeBooking.Application.Common.Logging;

/// <summary>Deletes old rolling log files of the configured file sink (T20, ADR-051). Implemented by Infrastructure.</summary>
public interface ILogFileCleaner
{
    /// <summary>
    /// Deletes log files of this application last written before <paramref name="cutoffUtc"/> and returns how many were
    /// deleted. Never touches other files; a file that cannot be deleted (locked, no permission) is skipped.
    /// </summary>
    int DeleteFilesOlderThan(DateTimeOffset cutoffUtc);
}
