using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

// The achievements of a game from Steam, out of the files Steam keeps for itself: no key, no internet, and also for a profile that is private. Reads only.
// appcache/stats/UserGameStatsSchema_<game>.bin holds the list, UserGameStats_<account>_<game>.bin what was earned and when. Steam writes both when the game
// has run on this PC, so a game that was never started here has none. The format was worked out on the files themselves (17 games, 27 December 2026).
public static class SteamStats
{
    private const int Largest = 32 * 1024 * 1024;

    // Pictures: where the picture of each achievement can be loaded, as it is now, by its id.
    public sealed record Found(GameAchievements All, IReadOnlyDictionary<string, string> Pictures);

    // Null: Steam knows nothing about it on this PC, or it has no achievements. Language is Steam's name of it, like "german".
    public static Found? Read(string steam, string app, string language)
    {
        if (app.Length is 0 or > 10 || !app.All(char.IsAsciiDigit)) return null;
        var folder = Path.Combine(steam, "appcache", "stats");
        Node list;
        try
        {
            if (Load(Path.Combine(folder, $"UserGameStatsSchema_{app}.bin")) is not { } schema) return null;
            list = schema[app] ?? schema;
        }
        catch (Exception error) when (Unusable(error)) { return null; } // Without the list nothing is said, and the internet may still know it.

        List<string> problems = [];
        Node? mine = null;
        try
        {
            // Without this file nobody knows what was earned, for example on another PC. "None found yet" would be a guess.
            if (Newest(folder, app) is not { } file || (mine = Load(file)) == null) return null;
        }
        catch (Exception error) when (Unusable(error)) { problems.Add("What Steam has noted about this game could not be read."); }
        var progress = mine?["cache"] ?? mine;

        List<Listed> all = [];
        List<Earned> earned = [];
        Dictionary<string, string> pictures = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (number, stat) in list["stats"]?.Children ?? [])
        {
            // Up to 32 achievements share one number, one bit for each.
            if (stat["bits"] is not { } bits) continue;
            var own = progress?[number];
            uint done = unchecked((uint)(own?["data"]?.Number ?? 0));
            foreach (var (place, one) in bits.Children)
            {
                // The name of the entry is the bit. One game of 17 (Garry's Mod) writes it down a second time.
                if (one["name"]?.Text is not { Length: > 0 } id || (one["bit"]?.Number ?? (long.TryParse(place, NumberStyles.None, CultureInfo.InvariantCulture, out long named) ? named : -1)) is not (>= 0 and <= 31 and var bit) || all.Any(other => other.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
                var shown = one["display"];
                bool unlocked = (done >> (int)bit & 1) != 0;
                all.Add(new(id, In(shown?["name"], language) ?? ProgressFile.Readable(id), In(shown?["desc"], language) ?? "", shown?["hidden"] is { } hidden && (hidden.Text ?? $"{hidden.Number}") == "1", null, null));
                if ((shown?[unlocked ? "icon" : "icon_gray"] ?? shown?["icon"])?.Text is { } picture && Picture(picture))
                    pictures[id] = $"https://shared.akamai.steamstatic.com/community_assets/images/apps/{app}/{picture}";
                if (!unlocked) continue;
                var at = own?["AchievementTimes"]?[bit.ToString(CultureInfo.InvariantCulture)]?.Number;
                earned.Add(new(id, true, at is > 0 ? DateTimeOffset.FromUnixTimeSeconds(unchecked((uint)at.Value)) : null, null));
            }
        }
        if (all.Count == 0) return null;
        return new(LocalAchievements.Join($"steam:{app}", [.. all], earned, problems.Count > 0 ? ProgressState.Unreadable : ProgressState.Read, problems), pictures);
    }

    // Several people can use Steam on this PC. The one who played last is the one who sits here.
    private static string? Newest(string folder, string app) => new DirectoryInfo(folder).EnumerateFiles($"UserGameStats_*_{app}.bin")
        .Where(file => file.Name.Split('_') is [_, var account, _] && account.All(char.IsAsciiDigit)).OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()?.FullName;

    // A name out of a file goes into an address, so it may only be what Steam writes: a checksum and an ending.
    private static bool Picture(string name) => name.Length <= 64 && name.Split('.') is [var sum, "jpg" or "png" or "jpeg"] && sum.Length > 0 && sum.All(char.IsAsciiHexDigit);

    private static bool Unusable(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException;

    // The wanted language, then English, then any. "token" is a key for translators. Old games have one text for all.
    private static string? In(Node? texts, string language)
    {
        if (Filled(texts) is { } plain) return plain;
        return Filled(texts?[language]) ?? Filled(texts?["english"]) ?? texts?.Children.Where(one => !one.Key.Equals("token", StringComparison.OrdinalIgnoreCase)).Select(one => Filled(one.Node)).FirstOrDefault(text => text != null);

        static string? Filled(Node? node) => node?.Text?.Trim() is { Length: > 0 } text ? text : null;
    }

    // Null when there is no such file. Steam may be writing it, so nothing is locked against it.
    private static Node? Load(string path)
    {
        byte[] data;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > Largest) throw new InvalidDataException("Too large");
            data = new byte[file.Length];
            file.ReadExactly(data);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        int at = 0;
        return Node.Block(data, ref at, 0);
    }

    // Valve's binary format: a byte for the kind, the key, the value. Keys ignore case.
    private sealed class Node
    {
        private const int Deepest = 32;
        internal string? Text { get; private init; }
        internal long? Number { get; private init; }
        internal IReadOnlyList<(string Key, Node Node)> Children { get; private init; } = [];
        internal Node? this[string key] => Children.FirstOrDefault(one => one.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Node;

        internal static Node Block(byte[] data, ref int at, int depth)
        {
            if (depth > Deepest) throw new InvalidDataException("Nested too deeply");
            List<(string, Node)> children = [];
            while (true)
            {
                // The outermost one may end with the file. A file that was cut off ends inside of another one.
                if (at >= data.Length) return depth == 0 && children.Count > 0 ? new() { Children = children } : throw new InvalidDataException("Cut off");
                byte kind = data[at++];
                if (kind is 8 or 11) return new() { Children = children };
                var key = String(data, ref at);
                children.Add((key, kind switch
                {
                    0 => Block(data, ref at, depth + 1),
                    1 => new() { Text = String(data, ref at) },
                    2 or 4 or 6 => new() { Number = BinaryPrimitives.ReadInt32LittleEndian(Take(data, ref at, 4)) },
                    3 => new() { Number = (long)Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(Take(data, ref at, 4)), -1e15f, 1e15f) },
                    7 or 10 => new() { Number = BinaryPrimitives.ReadInt64LittleEndian(Take(data, ref at, 8)) },
                    _ => throw new InvalidDataException("Unknown kind")
                }));
            }
        }

        private static ReadOnlySpan<byte> Take(byte[] data, ref int at, int length)
        {
            if (at + length > data.Length) throw new InvalidDataException("Cut off");
            at += length;
            return data.AsSpan(at - length, length);
        }

        private static string String(byte[] data, ref int at)
        {
            int end = Array.IndexOf(data, (byte)0, at);
            if (end < 0) throw new InvalidDataException("Cut off");
            var text = Encoding.UTF8.GetString(data, at, end - at);
            at = end + 1;
            return text;
        }
    }
}
