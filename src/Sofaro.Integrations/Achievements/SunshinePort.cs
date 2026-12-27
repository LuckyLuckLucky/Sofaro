using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

// The port of Super Mario Sunshine with SMS Launcher (chasem-dev, MIT, state of 2026-12-27). The launcher keeps what was earned in its folder for
// application data: achievements.txt with "id Unix time" in each line, and a picture for each id. The names stand in the folder of the port,
// ext/achievements/achievements.json, and the launcher knows where that is. Both formats were read in its source (ach_store.cpp).
internal static class SunshinePort
{
    private const string Program = "SMS Launcher.exe";

    // Null when this is another game, or when the port was never set up.
    internal static GameAchievements? Read(string folder, string? applicationData, DateTimeOffset now)
    {
        if (Data(folder, applicationData) is not { } data) return null;
        List<string> problems = [];
        // Its own trouble says nothing about the achievements.
        SmallFile.Read(Path.Combine(data, "preferences.json"), "preferences.json", Port, [], out var port);
        if (string.IsNullOrEmpty(port)) return null;
        bool whole = SmallFile.Read(Path.Combine(port, "ext", "achievements", "achievements.json"), "The list of achievements", text => List(text, Path.Combine(data, "achievement-icons")), problems, out var list);
        if (whole && list == null) return null;
        bool complete = SmallFile.Read(Path.Combine(data, "achievements.txt"), "achievements.txt of SMS Launcher", text => EarnedIn(text, now), problems, out var earned);
        return LocalAchievements.Join("port", list, earned ?? [], !complete ? ProgressState.Unreadable : earned != null ? ProgressState.Read : ProgressState.None, problems);
    }

    internal static string[] Files(string folder, string? applicationData) => Data(folder, applicationData) is { } data ? [Path.Combine(data, "achievements.txt")] : [];

    private static string? Data(string folder, string? applicationData) =>
        !string.IsNullOrEmpty(applicationData) && File.Exists(Path.Combine(folder, Program)) ? Path.Combine(applicationData, "sms-launcher") : null;

    // Empty when it names none. A path into the network could hold up everything.
    private static string Port(string text)
    {
        using var all = JsonDocument.Parse(text);
        return all.RootElement.ValueKind == JsonValueKind.Object && all.RootElement.TryGetProperty("repo", out var repo) && repo.ValueKind == JsonValueKind.String
            && repo.GetString() is { } path && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") ? path : "";
    }

    private static Listed[] List(string text, string icons)
    {
        using var all = JsonDocument.Parse(text);
        if (all.RootElement.ValueKind != JsonValueKind.Object || !all.RootElement.TryGetProperty("achievements", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("is damaged");
        return [.. list.EnumerateArray().Select(one =>
        {
            if (one.ValueKind != JsonValueKind.Object || !one.TryGetProperty("id", out var number) || !number.TryGetInt32(out int id)) throw new InvalidDataException("is damaged");
            string? Said(string name) => one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var icon = SmallFile.Inside(icons, key + ".png");
            return new Listed(key, Said("title") is { Length: > 0 } title ? title : key, Said("description") ?? "", false, icon, icon);
        }).DistinctBy(one => one.Id)];
    }

    private static Earned[] EarnedIn(string text, DateTimeOffset now) => [.. text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).Select(line =>
        line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var id, var at, ..] && int.TryParse(id, out _) && ProgressFile.Number(at) is { } time
            ? new Earned(id, true, ProgressFile.Time(time, now), null) : throw new InvalidDataException("is damaged"))];
}
