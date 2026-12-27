using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

// Ports that bring their own list: config/community_achievements with list.tsv (id, name, text, need, value),
// earned.tsv (id, Unix time) and img/<id>.png. Certain: seen in a real port, and Lumen 1.5 reads it the same way.
internal static class PortList
{
    private const int Deepest = 2;

    // Null when the port has no list. The same port in another folder can hold the progress, so copies are the folders of the other installations.
    internal static GameAchievements? Read(string folder, IEnumerable<string> copies, DateTimeOffset now, CancellationToken stop)
    {
        List<string> problems = [];
        List<Earned> earned = [];
        (Listed One, AchievementProgress? Progress)[]? list = null;
        bool found = false, any = false, complete = true;
        foreach (var set in Sets(folder, copies, stop))
        {
            found = true;
            SmallFile.Read(Path.Combine(set, "list.tsv"), Name("list.tsv"), text => List(text, set), problems, out var here);
            // A list without a common id belongs to another port.
            if (here != null && list != null && !here.Any(entry => list.Any(known => known.One.Id == entry.One.Id))) continue;
            list ??= here;
            complete &= SmallFile.Read(Path.Combine(set, "earned.tsv"), Name("earned.tsv"), text => EarnedIn(text, now), problems, out var mine);
            any |= mine != null;
            if (mine != null) earned.AddRange(mine);

            string Name(string file) => $"{file} of {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(set)))}";
        }
        if (!found || list is { Length: 0 } && earned.Count == 0 && problems.Count == 0) return null;
        // The list also says how far the player is.
        var all = earned.Concat(from entry in list ?? [] where entry.Progress != null select new Earned(entry.One.Id, false, null, entry.Progress));
        return LocalAchievements.Join("port", list?.Select(entry => entry.One).ToArray(), all,
            !complete ? ProgressState.Unreadable : any ? ProgressState.Read : ProgressState.None, problems);
    }

    // The list says how far the player is, so it changes too.
    internal static string[] Files(string folder, IEnumerable<string> copies, CancellationToken stop) => [.. Sets(folder, copies, stop).SelectMany(set => new[] { Path.Combine(set, "earned.tsv"), Path.Combine(set, "list.tsv") })];

    private static IEnumerable<string> Sets(string folder, IEnumerable<string> copies, CancellationToken stop)
    {
        return copies.Prepend(folder).SelectMany(Of).Distinct(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> Of(string game) => !Directory.Exists(game) ? [] :
            LocalAppId.Folders(Path.TrimEndingDirectorySeparator(Path.GetFullPath(game)), Deepest, stop)
                .Select(inner => Path.Combine(inner.Folder, "config", "community_achievements")).Where(set => File.Exists(Path.Combine(set, "list.tsv")));
    }

    private static (Listed One, AchievementProgress? Progress)[] List(string text, string set)
    {
        var rows = Rows(text);
        // The first line names the columns. A shorter line was cut off.
        int columns = rows.Length > 0 && rows[0][0].StartsWith('#') ? Math.Max(3, rows[0].Length) : 3;
        return [.. rows.Where(row => !row[0].StartsWith('#')).DistinctBy(row => row[0]).Select(row =>
        {
            if (row.Length < columns || row[0].Length == 0) throw new InvalidDataException("is damaged");
            var icon = SmallFile.Inside(Path.Combine(set, "img"), row[0] + ".png");
            return (new Listed(row[0], row[1].Length > 0 ? row[1] : ProgressFile.Readable(row[0]), row[2], false, icon, icon),
                row.Length < 5 ? null : ProgressFile.Progress(ProgressFile.Number(row[4]), ProgressFile.Number(row[3]), false));
        })];
    }

    private static Earned[] EarnedIn(string text, DateTimeOffset now) => [.. Rows(text).Where(row => !row[0].StartsWith('#')).Select(row =>
        row.Length >= 2 && row[0].Length > 0 && ProgressFile.Number(row[1]) is { } time
            ? new Earned(row[0], true, ProgressFile.Time(time, now), null) : throw new InvalidDataException("is damaged"))];

    private static string[][] Rows(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Trim().Length > 0).Select(line => line.Split('\t').Select(cell => cell.Trim()).ToArray())];
}
