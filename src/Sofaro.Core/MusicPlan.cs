namespace Sofaro.Core;

// The music of the player by folder. The name is empty for files that lie in no sub folder. Skipped are files of a kind Sofaro cannot play.
public sealed record MusicFiles(string Root, IReadOnlyDictionary<string, string[]> Folders, int Skipped = 0)
{
    public static readonly MusicFiles None = new("", new Dictionary<string, string[]>());
    public int Count => Folders.Sum(folder => folder.Value.Length);

    // How a file stands in the settings, so that it is found on another PC as well, and under Linux.
    public string Name(string file) => Path.GetRelativePath(Root, file).Replace('\\', '/');

    // Null: it does not lie there any more.
    public string? File(string name) => Folders.Values.SelectMany(files => files).FirstOrDefault(file => string.Equals(Name(file), name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What is played where: which folder belongs to a place, which file comes next, and where one goes on. Knows nothing of sound.</summary>
public sealed class MusicPlan(Random? random = null)
{
    // Lumen calls them so. "Main menu" is only heard where no console is chosen.
    private static readonly string[] Home = ["Main menu", "Hauptmenü"], General = ["", "General", "_General", "_Allgemein"];

    // How the folders of a console can be called besides its full name and the one without its maker.
    private static readonly Dictionary<string, string[]> Short = new()
    {
        ["Nintendo Entertainment System"] = ["NES"], ["Super Nintendo Entertainment System"] = ["SNES", "Super Nintendo"], ["Nintendo 64"] = ["N64"],
        ["Nintendo Game Boy Color"] = ["GBC"], ["Nintendo Game Boy Advance"] = ["GBA"], ["Nintendo Game Boy"] = ["GB"], ["Nintendo GameCube"] = ["NGC"],
        ["Sony PlayStation"] = ["PS1", "PSX"], ["Sony PlayStation 2"] = ["PS2"], ["Sony PlayStation 3"] = ["PS3"], ["Sony PlayStation 4"] = ["PS4"], ["Sony PS Vita"] = ["Vita", "PlayStation Vita"],
        ["Sony PSP"] = ["PlayStation Portable"], ["Sega Mega Drive"] = ["Genesis"], ["Sega Mega-CD"] = ["Sega CD"], ["NEC PC Engine"] = ["TurboGrafx 16", "NEC TurboGrafx 16"],
        ["MSX"] = ["Microsoft MSX"]
    };

    private readonly Random random = random ?? Random.Shared;
    private readonly Dictionary<string, List<string>> bags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> last = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string File, double At)> rests = new(StringComparer.Ordinal);
    private readonly HashSet<string> broken = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> places = new(StringComparer.Ordinal); // Asked in every frame.
    private MusicFiles files = MusicFiles.None;
    private Tune everywhere = Tune.Mine;
    private ConsoleMusic chosen = ConsoleMusic.None;
    private Func<string, string?> piece = _ => null;
    private const string Alone = "\n"; // Before a single file that is played like a folder of its own. No folder can be called so.

    public MusicFiles Files => files;
    public int Broken { get; private set; } // Counts up, so an answer that was kept can be asked for again.

    // The folder was read again. What is no longer there is not played any more.
    public void Take(MusicFiles next)
    {
        files = next;
        bags.Clear();
        broken.Clear();
        places.Clear();
    }

    // What the settings say. Piece: where a piece of Sofaro lies, null when it is missing.
    public void Choose(Tune everywhere, ConsoleMusic consoles, Func<string, string?> piece)
    {
        (this.everywhere, chosen, this.piece) = (everywhere, consoles, piece);
        places.Clear();
    }

    // Null: nothing is played here. Never the music of another console.
    public string? Folder(string? console) => places.TryGetValue(console ?? "", out var known) ? known : places[console ?? ""] = Find(console, console == null ? null : chosen.Of(console));

    // The same for a choice that is only tried. First what was chosen for the console, then its folder, then what is heard everywhere.
    public string? Find(string? console, string? choice) => Single(choice) ?? Folder(console == null ? Home : Names(console)) ?? (everywhere == Tune.Mine ? null : Single(everywhere.ToString())) ?? Folder(General);

    // The folder with the name of the console, if the player has made one.
    public string? OwnFolder(string console) => Folder(Names(console));

    private string? Single(string? choice) => choice != null && (piece(choice) ?? files.File(choice)) is { } file && !broken.Contains(file) ? Alone + file : null;

    private string? Folder(IEnumerable<string> names)
    {
        foreach (var name in names)
            if (files.Folders.Keys.FirstOrDefault(folder => Plain(folder) == Plain(name)) is { } found && Playable(found).Length > 0) return found;
        return null;
    }

    private static IEnumerable<string> Names(string console)
    {
        yield return console;
        foreach (var name in Short.GetValueOrDefault(console) ?? []) yield return name;
        // "Sega Saturn" is also "Saturn".
        if (console.IndexOf(' ') is > 0 and var end && console[..end] is "Nintendo" or "Sony" or "Microsoft" or "Sega" or "NEC" or "SNK" or "Bandai" or "Atari" or "Panasonic" or "Sinclair" or "Commodore" or "Mattel" or "Magnavox" or "GCE" or "Amstrad")
            yield return console[(console.IndexOf(' ') + 1)..];
    }

    // An underscore says "for all" and is no spelling.
    private static string Plain(string name) => string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c == '_')).ToLowerInvariant();

    private string[] Playable(string folder) => folder.StartsWith(Alone, StringComparison.Ordinal) ? [.. new[] { folder[Alone.Length..] }.Where(file => !broken.Contains(file))] : [.. files.Folders.GetValueOrDefault(folder, []).Where(file => !broken.Contains(file))];

    // The file to play now and where it goes on. Null when none of them can be played.
    public (string File, double At)? Next(string folder)
    {
        var there = Playable(folder);
        if (rests.Remove(folder, out var rest) && there.Contains(rest.File)) return rest;
        if (there.Length == 0) return null;
        if (!bags.TryGetValue(folder, out var bag)) bags[folder] = bag = [];
        bag.RemoveAll(file => !there.Contains(file));
        if (bag.Count == 0)
        {
            // Every file once before one comes again, and the last one is not the first of the next round.
            bag.AddRange(there);
            for (int i = bag.Count - 1; i > 0; i--)
            {
                int other = random.Next(i + 1);
                (bag[i], bag[other]) = (bag[other], bag[i]);
            }
            if (bag.Count > 1 && last.GetValueOrDefault(folder) == bag[^1]) (bag[0], bag[^1]) = (bag[^1], bag[0]);
        }
        var file = bag[^1];
        bag.RemoveAt(bag.Count - 1);
        last[folder] = file;
        return (file, 0);
    }

    // The player goes to another place in the middle of this file.
    public void Rest(string folder, string file, double at) => rests[folder] = (file, at);

    // It is not asked for again until the folder is read again.
    public void Failed(string file)
    {
        broken.Add(file);
        Broken++;
        places.Clear();
    }

    // One line for the settings.
    public string Help(string own)
    {
        int bad = files.Folders.Values.Sum(folder => folder.Count(broken.Contains));
        var unheard = bad == 0 ? "" : bad == files.Count ? " None of them can be played." : bad == 1 ? $" {Path.GetFileName(files.Folders.Values.SelectMany(folder => folder).First(broken.Contains))} cannot be played." : $" {bad} of them cannot be played.";
        var skipped = files.Skipped == 0 ? "" : files.Skipped == 1 ? " One file is of a kind Sofaro cannot play." : $" {files.Skipped} files are of a kind Sofaro cannot play.";
        return files.Count == 0
            ? $"No music was found. Copy MP3, OGG or WAV files to {own}, and those for one console into a folder with its name.{skipped}"
            : $"{(files.Count == 1 ? "One file" : $"{files.Count} files")} in {files.Root}. A folder with the name of a console is heard only there.{unheard}{skipped}";
    }
}
