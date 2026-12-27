using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

// Achievements of PC games that do not run through Steam, from the files the games write themselves. Reads only.
// Where the files lie and the order of the search follow Lumen 1.5 (LocalAchievements.cs), checked against the projects
// named in ProgressFile.cs. Works offline: titles and pictures come only from the game folder.
// ApplicationData: the folder of the player for it, where a port with a launcher keeps its progress.
public sealed class LocalAchievements(Func<string[]> progressFolders, TimeProvider time, string? applicationData = null)
{
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // Call it on a worker. Folder is the game, otherGames the folders of all other games, copies those of other installations of the same game.
    // Language is Steam's name of it, like "german". Null when the game has no achievements here. Only stopping throws.
    public GameAchievements? Read(string folder, IEnumerable<string> otherGames, IEnumerable<string> copies, string language, CancellationToken stop)
    {
        var now = time.GetUtcNow();
        if (!Directory.Exists(folder)) return new("", [], false, ProgressState.Unreadable, "The folder of the game was not found.");
        if (!LocalAppId.HoldsOthers(folder, otherGames) && PortList.Read(folder, copies, now, stop) is { } port) return port;
        if (SunshinePort.Read(folder, applicationData, now) is { } sunshine) return sunshine;
        var app = LocalAppId.Find(folder, otherGames, stop);
        if (app.Problem != null) return new("", [], false, ProgressState.None, app.Problem);

        List<string> problems = [];
        Listed[]? list = null;
        foreach (var settings in app.SettingsFolders)
            if (list == null && SmallFile.Read(Path.Combine(settings, "achievements.json"), "The list of achievements", text => ListIn(text, settings), problems, out var here))
                list = here;

        List<Earned> earned = [];
        bool any = false, complete = true;
        foreach (var (file, name) in app.Id == null ? [] : Places(app))
        {
            stop.ThrowIfCancellationRequested();
            // OnlineFix makes its file at the first start and writes into it only when something is earned.
            if (name.StartsWith(ProgressFolders.OnlineFix + "/", StringComparison.Ordinal) && new FileInfo(file) is { Exists: true, Length: 0 }) continue;
            bool json = file.EndsWith(".json", StringComparison.Ordinal);
            // Some games keep the list where the progress belongs.
            Listed[]? beside = null;
            complete &= SmallFile.Read(file, name, text => json ? Json(text) : ProgressFile.FromIni(text, now), problems, out var mine);
            list ??= beside;
            if (mine == null || beside != null) continue;
            any = true;
            earned.AddRange(mine);

            Earned[] Json(string text)
            {
                using var document = JsonDocument.Parse(text, Lenient);
                if (document.RootElement.ValueKind != JsonValueKind.Array) return ProgressFile.Json(document.RootElement, now);
                beside = SteamList.Parse(document.RootElement, Path.GetDirectoryName(file)!, language);
                return [];
            }
        }
        if (list is null or [] && !any && problems.Count == 0) return null;
        return Join($"steam:{app.Id}", list is [] ? null : list, earned, !complete ? ProgressState.Unreadable : any ? ProgressState.Read : ProgressState.None, problems);

        Listed[] ListIn(string text, string settings)
        {
            using var document = JsonDocument.Parse(text, Lenient);
            return SteamList.Parse(document.RootElement, settings, language);
        }
    }

    // Every file in which something earned can appear, whether it is there yet or not. Searches the folder of the game, so once.
    public string[] Files(string folder, IEnumerable<string> otherGames, IEnumerable<string> copies, CancellationToken stop)
    {
        if (!Directory.Exists(folder)) return [];
        if (!LocalAppId.HoldsOthers(folder, otherGames) && PortList.Files(folder, copies, stop) is { Length: > 0 } port) return port;
        if (SunshinePort.Files(folder, applicationData) is { Length: > 0 } sunshine) return sunshine;
        var app = LocalAppId.Find(folder, otherGames, stop);
        return app is { Problem: null, Id: not null } ? [.. Places(app).Select(place => place.File)] : [];
    }

    // The name is for messages and tells nothing about the player.
    private IEnumerable<(string File, string Name)> Places(LocalApp app)
    {
        var folders = progressFolders().ToList();
        if (app.SavesName is { } renamed)
            folders.AddRange(folders.Where(folder => Path.GetFileName(folder) == ProgressFolders.Renameable).Select(folder => Path.Combine(Path.GetDirectoryName(folder)!, renamed)).ToArray());
        return from folder in folders.Concat(app.SaveFolders).Distinct(StringComparer.OrdinalIgnoreCase)
               from file in ProgressFolders.Files(app.Id!)
               select (Path.Combine(folder, file), $"{Path.GetFileName(folder)}/{file.Replace('\\', '/')}");
    }

    // The list with what the player did. One that was earned and is not in the list is added, so nothing earned disappears.
    internal static GameAchievements Join(string key, Listed[]? list, IEnumerable<Earned> earned, ProgressState state, List<string> problems)
    {
        var done = new Dictionary<string, Earned>(StringComparer.OrdinalIgnoreCase);
        foreach (var one in earned) done[one.Id] = done.TryGetValue(one.Id, out var other) ? Both(other, one) : one;
        List<Achievement> all = [];
        foreach (var one in list ?? [])
        {
            done.Remove(one.Id, out var mine);
            bool unlocked = mine?.Unlocked ?? false;
            all.Add(new(one.Id, one.Title, one.Description, one.Hidden, unlocked ? one.Icon : one.LockedIcon, unlocked, mine?.At, mine?.Progress));
        }
        all.AddRange(done.Values.Where(one => list == null || one.Unlocked)
            .Select(one => new Achievement(one.Id, ProgressFile.Readable(one.Id), Unlocked: one.Unlocked, UnlockedAt: one.At, Progress: one.Progress)));
        return new(key, [.. all], list != null, state, problems.Count == 0 ? null : string.Join(" ", problems));
    }

    // The same achievement in two places: earned once is earned, at the earlier time, and the bar that is further counts.
    private static Earned Both(Earned a, Earned b)
    {
        bool unlocked = a.Unlocked || b.Unlocked;
        var at = a.At is { } first && b.At is { } second ? (first < second ? first : second) : a.At ?? b.At;
        var progress = a.Progress == null || b.Progress?.Value > a.Progress.Value ? b.Progress : a.Progress;
        return new(a.Id, unlocked, at, unlocked && progress != null ? progress with { Value = progress.Goal } : progress);
    }
}
