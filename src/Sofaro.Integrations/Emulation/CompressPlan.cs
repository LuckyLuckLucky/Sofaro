using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

public enum CompressKind { ChdCd, ChdDvd, Rvz, Cso, Wua, Z3ds, Zar, Zip }

// One disc. Files are all that belong to it, Main first. Target lies beside it.
public sealed record CompressPiece(CompressKind Kind, string Main, string[] Files, string Target);

// List: a list of discs that has to name the new files, and its new text. Its place stays the same.
public sealed record CompressPlan(string Console, string OldKey, string NewKey, CompressPiece[] Pieces, string? List, string? ListText, long Size)
{
    // Where it all happens. Every file of a plan lies directly in it.
    public string Folder => Path.GetDirectoryName(Pieces[0].Main)!;
    public CompressKind Kind => Pieces[0].Kind;

    // Nothing of it was written in the last two minutes. A game that is still being copied looks whole long before it is.
    public bool Rests(DateTime now)
    {
        try
        {
            return Pieces.SelectMany(piece => piece.Files).SelectMany(file => Directory.Exists(file) ? Directory.EnumerateFiles(file, "*", SearchOption.AllDirectories) : [file])
                .All(file => now - new[] { File.GetLastWriteTimeUtc(file), File.GetCreationTimeUtc(file) }.Max() is var age && (age > TimeSpan.FromMinutes(2) || age < TimeSpan.FromDays(-1)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    public string Format => Kind switch { CompressKind.Rvz => "RVZ", CompressKind.Cso => "CSO", CompressKind.Wua => "WUA", CompressKind.Z3ds => "Z3DS", CompressKind.Zar => "ZAR", CompressKind.Zip => "ZIP", _ => "CHD" };
}

// The games that were tried and stay as they are, for example because they do not get smaller. One whose files have changed is tried again.
public sealed class Unconverted(string profile)
{
    private readonly string file = Path.Combine(profile, "not-converted.json");
    private readonly Lock gate = new();
    private HashSet<string>? known;

    private HashSet<string> Known => known ??= Lookup.CacheFile.Read<string[]>(file) is { } all ? new(all, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
    private static string Mark(CompressPlan plan) => $"{plan.OldKey}|{plan.Size}";

    public bool Has(CompressPlan plan) { lock (gate) return Known.Contains(Mark(plan)); }

    public void Add(CompressPlan plan)
    {
        lock (gate)
        {
            if (!Known.Add(Mark(plan))) return;
            try { Lookup.CacheFile.Write(file, Known.Order(StringComparer.OrdinalIgnoreCase).ToArray()); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Then it is tried once more after the next start.
        }
    }
}

// What converts the games. They lie on this PC already, Sofaro brings none of them.
public sealed record CompressTools(string? Chdman = null, string? DolphinTool = null, string? Maxcso = null, string? Zarchive = null, string? RomConverto = null)
{
    // Sofaro makes a .zip itself.
    public string? For(CompressKind kind) => kind switch { CompressKind.Rvz => DolphinTool, CompressKind.Cso => Maxcso, CompressKind.Wua or CompressKind.Zar => Zarchive, CompressKind.Z3ds => RomConverto, CompressKind.Zip => "", _ => Chdman };
    public static string Name(CompressKind kind) => kind switch { CompressKind.Rvz => "DolphinTool", CompressKind.Cso => "maxcso", CompressKind.Wua or CompressKind.Zar => "zarchive", CompressKind.Z3ds => "rom-converto", _ => "chdman" };

    // Beside the emulators, in a folder "Tools" beside them, and in the folder of each emulator. DolphinTool comes with Dolphin and fits to it.
    public static CompressTools Find(IEnumerable<string> places, InstalledEmulator[] installed)
    {
        string[] own = [.. installed.Select(one => Path.GetDirectoryName(one.Program)!)];
        string[] folders = [.. places.SelectMany(place => new[] { Path.Combine(place, "Tools"), Path.Combine(place, "..", "Tools") }).Concat(own).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)];
        string? Named(IEnumerable<string> where, string name) => where.Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name)).FirstOrDefault(File.Exists);
        return new(Named(folders, "chdman"), Named(installed.Where(one => one.Info.Name == "Dolphin").Select(one => Path.GetDirectoryName(one.Program)!), "DolphinTool"), Named(folders, "maxcso"), Named(folders, "zarchive"), Named(folders, "rom-converto"));
    }
}

/// <summary>Whether a game can be stored smaller, and what that means for its files. It only looks. After the rules of Lumen 1.5 (RomCompressor.cs): discs become
/// CHD, GameCube and Wii RVZ, PSP CSO, Wii U WUA, 3DS Z3DS, Xbox 360 ZAR and the games of old cartridges ZIP. All of these give back every byte of what is on the disc, and GameCompressor compares it each time.</summary>
public static partial class CompressRules
{
    // A CD as it is written by its makers: a list and its tracks. The files behind the names are never guessed.
    private static readonly HashSet<string> OnCd = ["Sony PlayStation", "Sega Mega-CD", "Sega Saturn", "Sega Dreamcast", "NEC PC Engine", "SNK Neo Geo CD", "Panasonic 3DO", "Sony PlayStation 2"];
    // Games of cartridges: one file, and every emulator for them reads a .zip. The endings are those of Lumen.
    private static readonly HashSet<string> OnCartridge = ["nes", "fds", "unf", "sfc", "smc", "n64", "z64", "v64", "gb", "gbc", "dmg", "gba", "nds", "vb", "min", "sms", "md", "gen", "smd", "gg", "32x", "pce", "ngp", "ngc", "ws", "wsc",
        "a26", "a78", "lnx", "j64", "jag", "rom", "mx1", "mx2", "int"];
    private static readonly string[] Lists = ["cue", "gdi", "m3u", "m3u8", "toc", "ccd", "mds"];

    // A quick no for a game that is small already, so nobody has to look into its folder. Only the name is looked at.
    public static bool Perhaps(EmulationData data, string? console, string key) => data.System(console) is { } system &&
        (EmulationData.Extension(key) is "m3u" or "m3u8" || Kind(data, system, key) != null || system.Name is "Nintendo Wii U" or "Microsoft Xbox 360" && !system.Extensions.Contains(EmulationData.Extension(key)));

    // Null for both: there is nothing to offer, for example because it is small already.
    public static (CompressPlan? Plan, string? Problem) Of(EmulationData data, string? console, string key)
    {
        if (data.System(console) is not { } system) return default;
        try
        {
            if (Directory.Exists(key)) return system.Name switch { "Nintendo Wii U" => Folder(system, key, CompressKind.Wua), "Microsoft Xbox 360" => Folder(system, key, CompressKind.Zar), _ => default };
            if (!File.Exists(key) || Path.GetDirectoryName(key) is not { } folder) return default;
            string[] all = Directory.GetFiles(folder);
            var ending = EmulationData.Extension(key);
            bool list = ending is "m3u" or "m3u8";
            string[] discs;
            if (list)
            {
                if (GameParts.LeadsAway(key)) return No(Say.It("Its discs lie in other folders than their list. Sofaro leaves it as it is."));
                discs = [.. GameParts.Listed(key)];
                if (discs.Length == 0 || discs.All(disc => Kind(data, system, disc) == null)) return default;
                if (discs.Any(disc => !Same(Path.GetDirectoryName(disc)!, folder))) return No(Say.It("Its discs lie in other folders than their list. Sofaro leaves it as it is."));
            }
            else
            {
                if (Kind(data, system, key) is not { } own) return default;
                // The other discs would be games of their own beside a disc in another format.
                bool alone = own is CompressKind.Zip or CompressKind.Z3ds;
                discs = alone ? [key] : GameParts.Discs(all, key);
                if (!alone && GameParts.IsPart(Path.GetFileName(folder))) return No(Say.It("Each of its discs lies in a folder of its own. Sofaro leaves it as it is."));
            }
            List<CompressPiece> pieces = [];
            foreach (var disc in discs)
            {
                if (!File.Exists(disc)) return No(Say.It($"{Path.GetFileName(disc)} is missing, so the game is not whole."));
                if (GameParts.LeadsAway(disc)) return No(Say.It("Its tracks lie in another folder. Sofaro leaves it as it is."));
                if (Kind(data, system, disc) is not { } kind) return No(Say.It("Its discs are stored in different ways. Sofaro leaves it as it is."));
                string[] tracks = EmulationData.Extension(disc) is "cue" or "gdi" ? [.. GameParts.Listed(disc).Distinct(StringComparer.OrdinalIgnoreCase)] : [];
                if (EmulationData.Extension(disc) is "cue" or "gdi" && tracks.Length == 0) return No(Say.It($"{Path.GetFileName(disc)} names no tracks, so the game is not whole."));
                // Sound in a .wav loses the head of its file, and in every other form it is another track afterwards.
                if (EmulationData.Extension(disc) == "cue" && !GameParts.IsPlain(disc)) return No(Say.It("Some of its tracks are sound files. Sofaro leaves it as it is."));
                // chdman reads only capital letters. It finds no track otherwise and never comes to an end.
                if (EmulationData.Extension(disc) == "cue" && !GameParts.IsCapital(disc)) return No(Say.It("Its list of tracks is written in an unusual way. Sofaro leaves it as it is."));
                foreach (var track in tracks)
                {
                    if (!Same(Path.GetDirectoryName(track)!, folder)) return No(Say.It("Its tracks lie in another folder. Sofaro leaves it as it is."));
                    if (!File.Exists(track)) return No(Say.It($"{Path.GetFileName(track)} is missing, so the game is not whole."));
                }
                if (kind == CompressKind.ChdDvd && new FileInfo(disc).Length % 2048 != 0) return No(Say.It("Its image has a strange size. Sofaro leaves it as it is."));
                if (EmulationData.Extension(disc) == "wbfs" && File.Exists(Path.ChangeExtension(disc, ".wbf1"))) return No(Say.It("Its image is split into several files. Sofaro leaves it as it is."));
                var target = Path.ChangeExtension(disc, Ending(kind, disc));
                if (Path.Exists(target)) return No(Say.It($"There is a file {Path.GetFileName(target)} already."));
                pieces.Add(new(kind, disc, [disc, .. tracks], target));
            }
            // Two lists can name the same track. Then the other one would lose it.
            var taken = pieces.SelectMany(piece => piece.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (pieces.Sum(piece => piece.Files.Length) != taken.Count || pieces.Select(piece => piece.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pieces.Count) return No(Say.It("Two of its discs share a file. Sofaro leaves it as it is."));
            foreach (var other in all.Where(file => Lists.Contains(EmulationData.Extension(file)) && !taken.Contains(file) && !Same(file, key)))
                if (GameParts.Listed(other).Any(taken.Contains) || EmulationData.Extension(other) is "ccd" or "mds" or "toc" && taken.Contains(Path.ChangeExtension(other, EmulationData.Extension(other) == "mds" ? ".mdf" : ".img")))
                    return No(Say.It($"{Path.GetFileName(other)} uses the same files. Sofaro leaves it as it is."));
            var size = taken.Sum(file => new FileInfo(file).Length);
            return (new(system.Name, key, list ? key : pieces[0].Target, [.. pieces], list ? key : null, list ? Named(key, pieces) : null, size), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return No(Say.It("The files of the game could not be read.")); }

        static (CompressPlan?, string?) No(string problem) => (null, problem);
    }

    private static CompressKind? Kind(EmulationData data, ConsoleInfo system, string file) => (system.Name, EmulationData.Extension(file)) switch
    {
        ("Nintendo GameCube" or "Nintendo Wii", "iso" or "gcm" or "gcz" or "ciso" or "wbfs" or "wia") => CompressKind.Rvz,
        ("Sony PSP", "iso") => CompressKind.Cso,
        ("Sony PlayStation 2", "iso") => CompressKind.ChdDvd,
        ("Nintendo 3DS", "3ds" or "cci" or "cxi" or "cia" or "3dsx") => CompressKind.Z3ds,
        // Lumen takes the .iso of a CD too. It does not say how its sectors were read, so nobody knows whether the game still starts, and the old file is deleted.
        (var name, "cue" or "gdi") when OnCd.Contains(name) && system.Extensions.Contains("chd") => CompressKind.ChdCd,
        // Only when each way to start it can read one.
        (_, var ending) when OnCartridge.Contains(ending) && system.Start.Length > 0 && system.Start.All(start => (start.Archives ?? data.Emulators.FirstOrDefault(one => one.Name == start.Emulator)?.Archives ?? []).Contains("zip")) => CompressKind.Zip,
        _ => null
    };

    private static string Ending(CompressKind kind, string file) => kind switch
    {
        CompressKind.Rvz => ".rvz", CompressKind.Cso => ".cso", CompressKind.Wua => ".wua", CompressKind.Zar => ".zar", CompressKind.Zip => ".zip",
        CompressKind.Z3ds => EmulationData.Extension(file) switch { "3ds" or "cci" => ".zcci", var other => ".z" + other }, _ => ".chd"
    };

    private static bool Same(string one, string other) => string.Equals(Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), StringComparison.OrdinalIgnoreCase);

    // The same list with the new names. Labels and remarks stay, and so does its encoding: every byte is one letter here. A remark can hold the name of a disc too.
    internal static string Named(string list, IReadOnlyCollection<CompressPiece> pieces)
    {
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(list));
        HashSet<CompressPiece> named = [];
        text = Line().Replace(text, line =>
        {
            foreach (var piece in pieces)
                if (line.Groups[2].Value.Equals(Bytes(Path.GetFileName(piece.Main)), StringComparison.OrdinalIgnoreCase))
                {
                    named.Add(piece);
                    return line.Groups[1].Value + Bytes(Path.GetFileName(piece.Target)) + line.Groups[3].Value;
                }
            return line.Value;
        });
        return named.Count == pieces.Count ? text : throw new IOException("The list is written in another way than its names.");

        static string Bytes(string name) => System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(name));
    }

    // A line that is no remark: the mark of UTF-8, blanks, a quote and a folder, then the name, then what is behind it.
    [System.Text.RegularExpressions.GeneratedRegex("""^((?:\u00EF\u00BB\u00BF)?(?![ \t]*(?:\u00EF\u00BB\u00BF)?[ \t]*#)[ \t]*"?(?:[^|\r\n]*[\\/])?)([^|\r\n\\/"]+?)("?[ \t]*(?:\|[^\r\n]*)?)(?=\r|\n|\z)""", System.Text.RegularExpressions.RegexOptions.Multiline)]
    private static partial System.Text.RegularExpressions.Regex Line();

    // Cemu wants the number and the version of the title in the archive.
    private static (CompressPlan?, string?) Folder(ConsoleInfo system, string key, CompressKind kind)
    {
        if (kind == CompressKind.Zar ? !File.Exists(Path.Combine(key, "default.xex")) : !File.Exists(Path.Combine(key, "meta", "meta.xml")) || !Directory.Exists(Path.Combine(key, "code")) || !Directory.Exists(Path.Combine(key, "content")) || Title(key) == null)
            return (null, Say.It("The folder of the game is not whole."));
        // The name stays the same: it gives the game its title, and a number in it tells which saves belong to it.
        var target = Path.TrimEndingDirectorySeparator(key) + Ending(kind, key);
        if (Path.Exists(target)) return (null, Say.It($"There is a file {Path.GetFileName(target)} already."));
        var own = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        var files = new DirectoryInfo(key).EnumerateFileSystemInfos("*", own).ToArray();
        if (files.Any(one => (one.Attributes & FileAttributes.ReparsePoint) != 0)) return (null, Say.It("The folder of the game holds links. Sofaro leaves it as it is."));
        return (new(system.Name, key, target, [new(kind, key, [key], target)], null, null, files.OfType<FileInfo>().Sum(file => file.Length)), null);
    }

    // "0005000010143600_v0", the name of the folder inside of the archive.
    internal static string? Title(string game)
    {
        try
        {
            using var reader = System.Xml.XmlReader.Create(Path.Combine(game, "meta", "meta.xml"), new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
            var root = System.Xml.Linq.XDocument.Load(reader).Root;
            var id = root?.Element("title_id")?.Value.Trim().ToLowerInvariant();
            var version = root?.Element("title_version")?.Value.Trim();
            return id is { Length: 16 } && id.All(char.IsAsciiHexDigit) ? $"{id}_v{(uint.TryParse(version, out uint number) ? number : 0)}" : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return null; }
    }
}
