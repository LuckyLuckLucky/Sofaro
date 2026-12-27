using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Emulation;

// What Sofaro knows about consoles and emulators, from emulation.json. The first version follows Lumen 1.5's emulation.json,
// the arguments also Playnite's emulator definitions (MIT), extensions and BIOS names the .info files of the RetroArch cores.

// Something an emulator cannot do without. Paths start in its BIOS folder: AnyOf names files of which one is enough,
// "folder/" a folder with something in it, "=section/key" the file a setting names. Bytes accepts any file of that size,
// because dumps have many names. Only limits it to some extensions.
public sealed record Need(string Name, string[]? AnyOf = null, long[]? Bytes = null, string[]? Only = null);

// One way to start the games of a console. The first one that can start the game wins.
// Database lists the arcade games the core knows.
public sealed record StartOption(string Emulator, string? Core = null, string[]? Archives = null, string? Database = null, Need[]? Needs = null);

// Folders are further names of the game folder. GameFolder lists the files that make a whole folder one game.
// Inside names the console in whose folder this one can lie. Skip matches names that are no game: updates, BIOS archives.
// Beside names an older console with which this one shares its folders most of the time. Own are the endings that only one of the two has.
// Titles are databases that translate short arcade names. LastYear is the last one in which games normally still appeared for it.
public sealed record ConsoleInfo(string Name, string[] Folders, string[] Extensions, StartOption[] Start, string[]? GameFolder = null,
    string? Inside = null, string? Skip = null, string[]? Titles = null, int? LastYear = null, string? Beside = null, string[]? Own = null)
{
    private Regex? skip;

    internal bool IsSkipped(string name) =>
        Skip != null && (skip ??= new(Skip, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).IsMatch(name);
}

// DataFolders are the places where the emulator can keep its settings, the first one with the file Settings counts.
// DiskSetting: a file and the key in it that says where the disk with the installed games lies.
// The ...Folder values are the defaults for the ...Setting values. InstalledGames holds games installed in the emulator itself.
// Portable is a folder beside the program. When it is there, the settings and all data lie in it, and PortableBios is the default for BiosFolder.
// From fs::get_config_dir in Utilities/File.cpp of RPCS3 and init_paths in vita3k/app/src/app_init.cpp of Vita3K, December 2026.
public sealed record EmulatorInfo(string Name, string[] Programs, string[] Arguments, string[]? InstalledArguments = null, string[]? Archives = null,
    string[]? DataFolders = null, string? Settings = null, string? BiosSetting = null, string? BiosFolder = null, string? CoreSetting = null,
    string? CoreFolder = null, string? DatabaseSetting = null, string? DatabaseFolder = null, string? InstalledGames = null,
    string? Portable = null, string? PortableBios = null, string[]? DiskSetting = null, bool OpenGl = false); // OpenGl: it draws with that, see FullFrame.

public sealed record EmulationData(int Version, string[] GameFolders, string[] Collections, string[] EmulatorFolders, string[] Archives,
    EmulatorInfo[] Emulators, ConsoleInfo[] Systems)
{
    public const int Current = 1;
    private Dictionary<string, ConsoleInfo> byFolder = [];
    private Dictionary<string, ConsoleInfo> beside = [];

    public static EmulationData Load()
    {
        using var file = typeof(EmulationData).Assembly.GetManifestResourceStream("emulation.json")!;
        using var text = new StreamReader(file);
        return Parse(text.ReadToEnd());
    }

    // Throws InvalidDataException for anything that would only show as a game that does not start.
    public static EmulationData Parse(string json)
    {
        EmulationData data;
        try { data = JsonSerializer.Deserialize(json, EmulationJson.Default.EmulationData) ?? throw new InvalidDataException("The emulator list is empty."); }
        catch (JsonException error) { throw new InvalidDataException($"The emulator list is damaged: {error.Message}", error); }
        if (data.Version != Current) throw new InvalidDataException($"The emulator list has version {data.Version}, this Sofaro reads version {Current}.");
        data.byFolder = new(StringComparer.Ordinal);
        foreach (var system in data.Systems)
        {
            foreach (var name in system.Folders.Prepend(system.Name).Select(GameTitle.Plain).Distinct())
                if (!data.byFolder.TryAdd(name, system)) throw new InvalidDataException($"Two consoles have the folder name {name}.");
            if (system.Extensions.Length == 0 && system.GameFolder == null) throw new InvalidDataException($"{system.Name} has no file types.");
            foreach (var start in system.Start)
            {
                if (data.Emulators.All(e => e.Name != start.Emulator)) throw new InvalidDataException($"{system.Name}: {start.Emulator} is not described.");
                if (data.Emulator(start).Arguments.Contains("{core}") != (start.Core != null)) throw new InvalidDataException($"{system.Name}: {start.Emulator} needs a core.");
                if (start.Needs?.Any(need => (need.AnyOf is { Length: > 0 }) == (need.Bytes is { Length: 2 })) == true)
                    throw new InvalidDataException($"{system.Name}: a needed file must be given by name or by size.");
            }
            try { system.IsSkipped(""); }
            catch (ArgumentException error) { throw new InvalidDataException($"{system.Name}: {error.Message}", error); }
        }
        data.beside = new(StringComparer.Ordinal);
        foreach (var system in data.Systems.Where(one => one.Beside != null))
        {
            if (data.Systems.FirstOrDefault(one => one.Name == system.Beside) is not { Own.Length: > 0 } other || system.Own is not { Length: > 0 } own || own.Intersect(other.Own).Any())
                throw new InvalidDataException($"{system.Name} and {system.Beside} cannot be told apart.");
            if (!data.beside.TryAdd(system.Name, other) || !data.beside.TryAdd(other.Name, system)) throw new InvalidDataException($"{system.Name} lies beside more than one console.");
        }
        return data;
    }

    // Capitals, spaces and hyphens do not matter: "Sega Mega-CD", "Nintendo Game boy".
    public ConsoleInfo? System(string? name) => name == null ? null : byFolder.GetValueOrDefault(GameTitle.Plain(name));

    // The other console whose games can lie in the folder of this one. Null for most.
    internal ConsoleInfo? Sibling(ConsoleInfo system) => beside.GetValueOrDefault(system.Name);

    // Whether any console has games with this ending.
    internal bool IsEnding(string extension) => (endings ??= [.. Systems.SelectMany(system => system.Extensions)]).Contains(extension);
    private HashSet<string>? endings;

    // One plays the games of the other, and they lie together in many libraries. There the folder decides, whatever a game says.
    internal static bool IsFamily(string one, string other) => one == other || Family.Contains(one) && Family.Contains(other);
    private static readonly string[] Family = ["Nintendo Game Boy", "Nintendo Game Boy Color"];

    /// <summary>The nearest folder of a console above this file, by its name, when that is another console than the one of the game. Two that share their folders are no difference.</summary>
    public string? OtherFolder(string file, string console)
    {
        for (var folder = Path.GetDirectoryName(file); folder != null; folder = Path.GetDirectoryName(folder))
            if (System(Path.GetFileName(folder)) is { } system) return IsFamily(system.Name, console) || Sibling(system)?.Name == console ? null : Path.GetFileName(folder);
        return null;
    }

    public bool DrawsWithOpenGl(string program) => Emulators.Any(one => one.OpenGl && one.Programs.Contains(Path.GetFileName(program), StringComparer.OrdinalIgnoreCase));

    internal EmulatorInfo Emulator(StartOption start) => Emulators.First(e => e.Name == start.Emulator);

    public bool IsArchive(string path) => Archives.Contains(Extension(path));

    internal static string Extension(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
}

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(EmulationData))]
internal sealed partial class EmulationJson : JsonSerializerContext;
