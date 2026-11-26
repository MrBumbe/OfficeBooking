using System.Text.Json;

namespace OfficeBooking.Application.Admin.Audit;

/// <summary>
/// Reads the <c>old_values</c>/<c>new_values</c> JSON objects written by the audit interceptor (ADR-027) – the diff view
/// of the audit viewer (T19). Tolerant: invalid or non-object JSON is treated as empty.
/// </summary>
public static class AuditValues
{
    /// <summary>Properties whose value can name the entity when it no longer exists (first match wins).</summary>
    private static readonly string[] LabelProperties = ["Code", "Name", "GroupName", "Key", "DomainUsername"];

    /// <summary>Old and new value per property: the old entry's order first, then properties only in the new values.</summary>
    public static IReadOnlyList<AuditValueChange> Compare(string? oldJson, string? newJson)
    {
        var oldValues = Read(oldJson);
        var newValues = Read(newJson);

        var names = new List<string>(oldValues.Count + newValues.Count);
        names.AddRange(oldValues.Keys);
        names.AddRange(newValues.Keys.Where(k => !oldValues.ContainsKey(k)));

        return [.. names.Select(name => new AuditValueChange(
            name,
            oldValues.TryGetValue(name, out var oldValue),
            oldValue,
            newValues.TryGetValue(name, out var newValue),
            newValue))];
    }

    /// <summary>Property names recorded in the entry (old values first, no duplicates).</summary>
    public static IReadOnlyList<string> PropertyNames(string? oldJson, string? newJson) =>
        [.. Read(oldJson).Keys.Concat(Read(newJson).Keys).Distinct(StringComparer.Ordinal)];

    /// <summary>A name stored in the entry's values (new values first), e.g. a deleted desk's <c>Code</c>.</summary>
    public static string? StoredLabel(string? oldJson, string? newJson)
    {
        foreach (var values in new[] { Read(newJson), Read(oldJson) })
        {
            foreach (var property in LabelProperties)
            {
                if (values.TryGetValue(property, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    /// <summary>Property → display text: strings unquoted, JSON null as <c>null</c>, everything else as raw JSON.</summary>
    private static Dictionary<string, string?> Read(string? json)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return values;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return values;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                values[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    _ => property.Value.GetRawText(),
                };
            }
        }
        catch (JsonException)
        {
            values.Clear();
        }

        return values;
    }
}
