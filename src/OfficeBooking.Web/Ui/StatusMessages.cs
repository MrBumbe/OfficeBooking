using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace OfficeBooking.Web.Ui;

/// <summary>Severity of a <see cref="StatusMessage"/>; maps to a Bootstrap contextual colour.</summary>
public enum StatusLevel
{
    Success,
    Info,
    Warning,
    Danger,
}

/// <summary>A one-off message shown as a toast on the next rendered page (Post/Redirect/Get).</summary>
public sealed record StatusMessage(StatusLevel Level, string Text);

/// <summary>
/// Stores status messages in TempData so they survive a redirect, and reads them back once in
/// <c>_StatusMessages</c>. Text is rendered HTML-encoded – never pass markup.
/// </summary>
public static class StatusMessages
{
    internal const string TempDataKey = "ob.status";

    public static void AddStatusMessage(this ITempDataDictionary tempData, StatusLevel level, string text)
    {
        ArgumentNullException.ThrowIfNull(tempData);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var messages = Read(tempData);
        messages.Add(new StatusMessage(level, text));
        tempData[TempDataKey] = JsonSerializer.Serialize(messages);
    }

    /// <summary>Returns and removes all pending messages.</summary>
    public static IReadOnlyList<StatusMessage> TakeStatusMessages(this ITempDataDictionary tempData)
    {
        ArgumentNullException.ThrowIfNull(tempData);
        var messages = Read(tempData);
        tempData.Remove(TempDataKey);
        return messages;
    }

    private static List<StatusMessage> Read(ITempDataDictionary tempData)
    {
        var raw = tempData.Peek(TempDataKey) as string;
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<StatusMessage>>(raw) ?? [];
        }
        catch (JsonException)
        {
            // Tampered or outdated cookie content – drop it rather than fail the page.
            return [];
        }
    }

    public static string CssClass(this StatusLevel level) => level switch
    {
        StatusLevel.Success => "success",
        StatusLevel.Warning => "warning",
        StatusLevel.Danger => "danger",
        _ => "info",
    };

    public static string IconClass(this StatusLevel level) => level switch
    {
        StatusLevel.Success => "bi-check-circle-fill",
        StatusLevel.Warning => "bi-exclamation-triangle-fill",
        StatusLevel.Danger => "bi-x-octagon-fill",
        _ => "bi-info-circle-fill",
    };
}
