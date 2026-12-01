using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;

namespace OfficeBooking.Infrastructure.Logging;

/// <summary>
/// Deletes old rolling files of the Serilog file sink configured in <c>Serilog:WriteTo:File:Args:path</c> (T20, ADR-051).
/// Only files named like the sink's rolled files (<c>{prefix}{date}[_NNN]{extension}</c> in the sink's folder) are
/// considered; anything else in the folder is left alone. A relative path is resolved like Serilog does (current directory).
/// </summary>
public sealed partial class LogFileCleaner(IConfiguration configuration, ILogger<LogFileCleaner> logger) : ILogFileCleaner
{
    /// <summary>Configuration key of the file sink's path template.</summary>
    public const string PathKey = "Serilog:WriteTo:File:Args:path";

    public int DeleteFilesOlderThan(DateTimeOffset cutoffUtc)
    {
        var template = configuration[PathKey];
        if (string.IsNullOrWhiteSpace(template))
        {
            return 0; // no file sink configured
        }

        var directory = Path.GetDirectoryName(template);
        directory = Path.GetFullPath(string.IsNullOrEmpty(directory) ? Directory.GetCurrentDirectory() : directory);
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var fileName = Path.GetFileName(template);
        var prefix = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        // Serilog rolls "name-.log" into "name-20261201.log" / "name-20261201_001.log" (hour/minute: more digits).
        var pattern = new Regex(
            "^" + Regex.Escape(prefix) + @"\d{4,12}(_\d{3,})?" + Regex.Escape(extension) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        var deleted = 0;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles(prefix + "*" + extension, SearchOption.TopDirectoryOnly))
        {
            if (!pattern.IsMatch(file.Name) || file.LastWriteTimeUtc >= cutoffUtc.UtcDateTime)
            {
                continue;
            }

            try
            {
                file.Delete();
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogDeleteFailed(ex, file.Name);
            }
        }

        return deleted;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Old log file {FileName} could not be deleted")]
    private partial void LogDeleteFailed(Exception exception, string fileName);
}
