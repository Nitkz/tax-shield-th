using System.Globalization;
using System.Text.Json;

namespace TaxShieldTH.DataCollector.Sec;

internal static class SecJsonHelpers
{
    public static bool TryGetItemsArray(JsonElement root, out JsonElement items)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("items", out var prop) &&
            prop.ValueKind == JsonValueKind.Array)
        {
            items = prop;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Array)
        {
            items = root;
            return true;
        }

        items = default;
        return false;
    }

    public static JsonElement UnwrapFirstElement(JsonElement root)
    {
        if (TryGetItemsArray(root, out var items) && items.GetArrayLength() > 0)
        {
            return items[0];
        }

        return root;
    }

    public static string? TryReadNextCursor(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("next_cursor", out var ncProp) &&
        ncProp.ValueKind == JsonValueKind.String
            ? ncProp.GetString()
            : null;

    public static string TryReadString(JsonElement obj, string propName) =>
        obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? (prop.GetString() ?? string.Empty).Trim()
            : string.Empty;

    public static DateOnly? TryReadDateOnly(JsonElement obj, string propName)
    {
        var raw = TryReadString(obj, propName);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var datePart = raw.Length >= 10 ? raw[..10] : raw;
        return DateOnly.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
    }

    public static decimal? TryReadDecimal(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var d)) return d;
        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return null;
    }

    public static List<(string UniqueId, string NameTh)> ParseAmcList(string json)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var doc = JsonDocument.Parse(json);
        if (!TryGetItemsArray(doc.RootElement, out var items)) return result;

        foreach (var elem in items.EnumerateArray())
        {
            var id = TryReadString(elem, "unique_id");
            if (string.IsNullOrWhiteSpace(id)) continue;

            var nameTh = TryReadString(elem, "name_th");
            if (string.IsNullOrWhiteSpace(nameTh))
            {
                nameTh = TryReadString(elem, "name_en");
            }
            result.Add((id, nameTh));
        }

        return result;
    }
}
