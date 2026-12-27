using System.Text.Json;

namespace Sofaro.Integrations.Achievements;

// One achievement of a list, without what the player did.
internal sealed record Listed(string Id, string Title, string Description, bool Hidden, string? Icon, string? LockedIcon);

// steam_settings/achievements.json: name, displayName, description, hidden, icon and icongray or icon_gray. Texts are plain or one per language.
// Certain: the example and the source of gbe_fork (LGPL, looked at).
internal static class SteamList
{
    internal static Listed[] Parse(JsonElement root, string folder, string language)
    {
        if (root.ValueKind != JsonValueKind.Array) throw new InvalidDataException("has an unknown format");
        Dictionary<string, Listed> found = new(StringComparer.OrdinalIgnoreCase);
        bool titled = false;
        foreach (var entry in root.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new InvalidDataException("has an unknown format");
            titled |= entry.TryGetProperty("displayName", out _);
            if (Text(entry, "name", language) is not { } id) continue;
            var icon = Picture("icon");
            found.TryAdd(id, new(id, Text(entry, "displayName", language) ?? ProgressFile.Readable(id), Text(entry, "description", language) ?? "",
                IsHidden(entry), icon, Picture("icon_gray") ?? Picture("icongray") ?? icon));

            string? Picture(string name) => Text(entry, name, language) is not { } file ? null
                : SmallFile.Inside(folder, file) ?? SmallFile.Inside(Path.Combine(folder, "achievement_images"), file);
        }
        // Without a single title it is some other list.
        if (!titled && root.GetArrayLength() > 0) throw new InvalidDataException("has an unknown format");
        return [.. found.Values];
    }

    private static bool IsHidden(JsonElement entry) => entry.TryGetProperty("hidden", out var hidden) && hidden.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => hidden.GetRawText() != "0",
        JsonValueKind.String => hidden.GetString() is "1" or "true",
        _ => false
    };

    // The wanted language, then English, then any. "token" is a key for translators.
    private static string? Text(JsonElement entry, string name, string language)
    {
        if (!entry.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.String) return Filled(value);
        if (value.ValueKind != JsonValueKind.Object) return null;
        var texts = value.EnumerateObject().Where(text => text.Value.ValueKind == JsonValueKind.String && Filled(text.Value) != null &&
            !text.Name.Equals("token", StringComparison.OrdinalIgnoreCase)).ToArray();
        return In(language) ?? In("english") ?? texts.Select(text => Filled(text.Value)).FirstOrDefault();

        string? In(string wanted) => texts.Where(text => text.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)).Select(text => Filled(text.Value)).FirstOrDefault();
        static string? Filled(JsonElement text) => text.GetString()!.Trim() is { Length: > 0 } filled ? filled : null;
    }
}
