using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Trailers;

/// <summary>Trailers of Steam that stay on this PC: "trailers" in the profile, one folder for each game with the pieces as they
/// came. Only what stands in trailers.json is whole. Any thread may use it.</summary>
public sealed partial class TrailerShelf
{
    private const int Version = 1, KeptDays = 30;
    internal const string ListName = "list.mpd", NoteName = "address.txt", Loading = ".next";

    // Address: without what follows "?", which changes without another video. Size: the only one that is there.
    internal sealed record Kept(string Address, string Size, long Bytes);
    // Gone: since when the game of a folder is not on this PC any more.
    private sealed record Content(int Version, Dictionary<string, Kept> Games, Dictionary<string, DateOnly>? Gone = null);

    private readonly string root, index;
    private readonly ConcurrentDictionary<string, Kept> games = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateOnly> gone = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock saving = new();

    public TrailerShelf(string profile)
    {
        root = Path.Combine(profile, "trailers");
        index = Path.Combine(root, "trailers.json");
        if (CacheFile.Read<Content>(index) is { Version: Version, Games: { } known } read)
        {
            foreach (var (id, kept) in known)
                if (kept is { Address: not null, Size: not null, Bytes: >= 0 } && IsName(id)) games[id] = kept;
            foreach (var (folder, day) in read.Gone ?? []) gone[folder] = day;
        }
        Look();
    }

    public int Count => games.Count;
    public long Bytes => games.Values.Sum(kept => kept.Bytes);

    // What lies here without an entry: half loaded, or from a list that was damaged. It can be deleted like the others.
    public (int Count, long Bytes) Loose { get; private set; }

    internal void Look()
    {
        try
        {
            var known = games.Keys.Select(Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] loose = [.. Made().Where(folder => !known.Contains(folder))];
            Loose = (loose.Length, loose.Sum(folder => new DirectoryInfo(folder).EnumerateFiles().Sum(file => file.Length)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // Whether one of these ids has this very video. The game it was kept for can have been joined into another one.
    public bool Holds(string address, IEnumerable<string> ids) => ids.Any(id => Of(id)?.Address == Plain(address));

    // The first of these ids that has one.
    public string? Find(params IEnumerable<string> ids) => ids.FirstOrDefault(games.ContainsKey);

    // Null when it went away in between.
    public SteamTrailer? Open(string id, string profile, Func<string, bool, ITrailerReader?> open) =>
        games.TryGetValue(id, out var kept) ? new(Folder(id), kept.Address, kept.Size, profile, open) : null;

    // Whole folders are deleted here. An id like ".." must never lead to another one.
    internal static bool IsName(string id) => CoverPalette.FileStem(id) is var name && name.Length > 0 && name[^1] is not ('.' or ' ') && Path.GetFileName(name) == name &&
        !name.Contains(':') && !name.EndsWith(Loading, StringComparison.OrdinalIgnoreCase);

    internal string Folder(string id) => IsName(id) ? Path.Combine(root, CoverPalette.FileStem(id)) : throw new InvalidDataException("Not the name of a folder");

    // Made here: the note is written first.
    private string[] Made() => Directory.Exists(root) ? [.. Directory.GetDirectories(root).Where(folder => File.Exists(Path.Combine(folder, NoteName)))] : [];

    // Folders without an entry, for example when the list was damaged. They count as not finished again, so the next search
    // completes them without loading a piece twice. A second one of the same game is not needed.
    internal void Tidy()
    {
        var known = games.Keys.Select(Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Made())
        {
            if (known.Contains(folder) || folder.EndsWith(Loading, StringComparison.OrdinalIgnoreCase)) continue;
            if (Directory.Exists(folder + Loading)) Leave(folder, folder + Loading);
            else Directory.Move(folder, folder + Loading);
        }
    }
    internal Kept? Of(string id) => games.GetValueOrDefault(id);
    internal static string Plain(string address) => address.Split('?')[0];
    internal static string Piece(string folder, string id, int number) => Path.Combine(folder, $"{id}-{number:00000}.m4s");

    // The entry comes last: without it nothing of the folder is ever played.
    internal void Add(string id, Kept kept)
    {
        var next = Folder(id) + Loading;
        Drop(id);
        if (Directory.Exists(Folder(id))) Leave(Folder(id), next);
        Directory.Move(next, Folder(id));
        games[id] = kept;
        Save();
    }

    // It cannot be played, or another one takes its place. A file the player put beside it stays.
    public void Drop(string id)
    {
        if (!IsName(id)) return;
        if (games.TryRemove(id, out _)) Save();
        if (Directory.Exists(Folder(id))) Clear(Folder(id));
    }

    // Only folders that were made here. A folder the player put beside them stays.
    public void DeleteAll()
    {
        games.Clear();
        gone.Clear();
        if (Directory.Exists(root)) Save();
        try
        {
            foreach (var folder in Made()) Directory.Delete(folder, true);
        }
        finally { Look(); }
    }

    // Here are all ids of the games that are still on this PC. A trailer whose game has been away for 30 days goes, and gives
    // back about 30 MB. It can be loaded again. The number of trailers that went.
    public int Sweep(IEnumerable<string> here, DateOnly today)
    {
        var stay = here.Where(IsName).Select(CoverPalette.FileStem).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Loaded halfway or without an entry, it belongs to its game all the same.
        var folders = Made().Where(folder => new DirectoryInfo(folder).LinkTarget == null).ToLookup(GameOf, StringComparer.OrdinalIgnoreCase);
        int went = 0;
        bool changed = false;
        foreach (var name in gone.Keys.Where(name => stay.Contains(name) || !folders.Contains(name))) changed |= gone.TryRemove(name, out _);
        try
        {
            foreach (var group in folders.Where(group => !stay.Contains(group.Key)))
            {
                // A day in the future comes from a wrong clock.
                if (!gone.TryGetValue(group.Key, out var since) || since > today)
                {
                    gone[group.Key] = today;
                    changed = true;
                }
                else if (today.DayNumber - since.DayNumber >= KeptDays)
                {
                    // The entry first: without it nothing of the folder is played.
                    foreach (var id in games.Keys.Where(id => string.Equals(CoverPalette.FileStem(id), group.Key, StringComparison.OrdinalIgnoreCase))) games.TryRemove(id, out _);
                    gone.TryRemove(group.Key, out _);
                    Save();
                    changed = false;
                    foreach (var folder in group) Clear(folder);
                    went++;
                }
            }
        }
        finally { if (changed) Save(); }
        if (went > 0) Look();
        return went;

        static string GameOf(string folder) => Path.GetFileName(folder) is var name && name.EndsWith(Loading, StringComparison.OrdinalIgnoreCase) ? name[..^Loading.Length] : name;
    }

    // Nobody pressed anything here, so a file that Sofaro did not write stays, and its folder with it. The note goes last:
    // a folder that is only half cleared is still known.
    internal static void Clear(string folder)
    {
        foreach (var file in Directory.GetFiles(folder))
            if (OwnFile().IsMatch(Path.GetFileName(file))) File.Delete(file);
        File.Delete(Path.Combine(folder, NoteName));
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    // One folder takes the place of another one. What Sofaro did not write goes along, and nothing is written over.
    private static void Leave(string from, string to)
    {
        Clear(from);
        if (!Directory.Exists(from)) return;
        foreach (var one in Directory.GetFileSystemEntries(from))
        {
            var (name, end) = (Path.GetFileNameWithoutExtension(one), Path.GetExtension(one));
            var target = Path.Combine(to, name + end);
            for (int i = 2; Path.Exists(target); i++) target = Path.Combine(to, $"{name} ({i}){end}");
            Directory.Move(one, target); // Files too.
        }
        Directory.Delete(from);
    }

    [GeneratedRegex(@"^(list\.mpd|.+-[0-9]{5}\.m4s|address\.txt\.part|list\.mpd\.part|.+-[0-9]{5}\.m4s\.part)$")]
    private static partial Regex OwnFile();

    private void Save()
    {
        lock (saving) CacheFile.Write(index, new Content(Version, new(games), gone.IsEmpty ? null : new(gone)));
    }
}
