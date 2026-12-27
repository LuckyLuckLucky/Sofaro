using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Emulation;

// The folders of the player in which emulators keep their data.
public sealed record UserFolders(string Roaming, string Local, string Documents)
{
    public static UserFolders Current() => new(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
}

// An emulator as it is on this PC. Missing holds the names of the needs that are not met right now.
public sealed record InstalledEmulator(EmulatorInfo Info, string Program, string BiosFolder, string? CoreFolder = null, string? DatabaseFolder = null,
    string? InstalledFolder = null)
{
    public HashSet<string> Cores { get; init; } = [];
    public HashSet<string> InstalledIds { get; init; } = [];
    public HashSet<string> Missing { get; init; } = [];
    // Database file and the games in it. A database that cannot be read is left out.
    public Dictionary<string, IReadOnlySet<string>> Known { get; init; } = [];
}

// Problems name what could not be read. Then a game that was not found is not gone, and a title that was not found is not wrong.
public sealed record FoundEmulators(InstalledEmulator[] All, string[] Problems);

// Looks which emulators are there and what they lack. Reads names, sizes and settings, never the content of a BIOS or key file.
public static partial class InstalledEmulators
{
    private const long LongestSettings = 4 * 1024 * 1024;

    // Places are folders whose sub folders can be emulators, the first place wins.
    public static FoundEmulators Find(EmulationData data, FoundFolders places, UserFolders user)
    {
        List<string> problems = [.. places.Problem is { } first ? [first] : Array.Empty<string>()];
        var folders = places.Folders.SelectMany(place => Subfolders(place, problems)).ToArray();
        List<InstalledEmulator> found = [];
        foreach (var info in data.Emulators)
            // The program tells which emulator it is, the folder can have any name.
            if (folders.SelectMany(folder => info.Programs.Select(program => Path.Combine(folder, program))).FirstOrDefault(File.Exists) is { } program)
                found.Add(Describe(data, info, program, user, problems));
        return new([.. found], [.. problems.Distinct()]);
    }

    private static InstalledEmulator Describe(EmulationData data, EmulatorInfo info, string program, UserFolders user, List<string> problems)
    {
        var own = Path.GetDirectoryName(program)!;
        var places = (info.DataFolders ?? ["{dir}"]).Select(place => Path.GetFullPath(Filled(place))).ToArray();
        var portable = info.Portable == null ? null : Path.Combine(own, info.Portable);
        if (!Directory.Exists(portable)) portable = null;
        var home = portable ?? places.FirstOrDefault(place => info.Settings != null && File.Exists(Path.Combine(place, info.Settings))) ?? own;
        var settings = info.Settings == null ? [] : Settings(Path.Combine(home, info.Settings));

        var bios = Folder(info.BiosSetting, (portable == null ? info.BiosFolder : info.PortableBios) ?? ".")!;
        var databases = Folder(info.DatabaseSetting, info.DatabaseFolder);
        var cores = Folder(info.CoreSetting, info.CoreFolder);
        var installed = info.InstalledGames == null ? null : Disk() is { } disk ? Path.Combine(disk, Path.GetFileName(info.InstalledGames)) : Path.GetFullPath(Path.Combine(bios, info.InstalledGames));
        var starts = data.Systems.SelectMany(system => system.Start).Where(start => start.Emulator == info.Name).ToArray();
        return new(info, program, bios, cores, databases, installed)
        {
            Cores = cores == null ? [] : [.. Files(cores, problems).Select(file => Path.GetFileName(file.Name))],
            InstalledIds = installed == null ? [] : new(Subfolders(installed, problems).Select(folder => Path.GetFileName(folder)), StringComparer.OrdinalIgnoreCase),
            Missing = [.. starts.SelectMany(start => start.Needs ?? []).Where(need => !IsMet(need)).Select(need => need.Name)],
            Known = databases == null ? [] : starts.Select(start => start.Database).OfType<string>().Distinct()
                .Select(name => (Name: name, Games: ArcadeNames.Known(Path.Combine(databases, name))))
                .Where(known => known.Games != null).ToDictionary(known => known.Name, known => known.Games!)
        };

        string? Folder(string? setting, string? standard)
        {
            if (standard == null) return null;
            var value = setting == null ? null : settings.GetValueOrDefault(setting);
            try
            {
                if (value is not (null or "" or "default"))
                    // RetroArch writes ":\cores" for a folder beside its program.
                    return value[0] == ':' ? Path.GetFullPath(Path.Combine(own, Native(value[1..]).TrimStart(Path.DirectorySeparatorChar)))
                        : Path.GetFullPath(Path.Combine(home, Native(value)));
            }
            catch (ArgumentException) { } // A damaged setting counts as none.
            return Path.GetFullPath(Path.Combine(home, Native(Filled(standard))));
        }

        // RPCS3 can have its disk anywhere: "/dev_hdd0/: $(EmulatorDir)dev_hdd0/", and above it "$(EmulatorDir): """. The saves are looked for in the same way (save-places.json).
        string? Disk()
        {
            const string root = "$(EmulatorDir)";
            if (info.DiskSetting is not [var file, var key]) return null;
            var lines = Lines(Path.Combine(home, Native(file)));
            if (lines.GetValueOrDefault(key) is not { Length: > 0 } value) return null;
            try
            {
                if (value.StartsWith(root, StringComparison.OrdinalIgnoreCase)) value = Path.Combine(lines.GetValueOrDefault(root) ?? "", value[root.Length..].TrimStart('/', '\\'));
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(home, Native(value))));
            }
            catch (ArgumentException) { return null; } // A damaged setting counts as none.
        }

        string Filled(string place) => place.Replace("{dir}", own).Replace("{roaming}", user.Roaming).Replace("{local}", user.Local).Replace("{documents}", user.Documents);

        bool IsMet(Need need) => need.AnyOf?.Any(IsThere) ?? Files(bios, problems).Any(file => file.Length >= need.Bytes![0] && file.Length <= need.Bytes[1]);

        bool IsThere(string name)
        {
            if (name[0] == '=') return settings.GetValueOrDefault(name[1..]) is { Length: > 0 } path && File.Exists(Path.Combine(home, path));
            var full = Path.Combine(bios, Native(name));
            return name[^1] == '/' ? Files(full, problems).Length + Subfolders(full, problems).Length > 0 : File.Exists(full);
        }
    }

    // What RetroArch itself says about a core, also about one that is not there yet.
    public static string? Licence(InstalledEmulator retroArch, string core)
    {
        var file = Path.Combine(Path.GetDirectoryName(retroArch.Program)!, "info", $"{core}_libretro.info");
        return Settings(file).GetValueOrDefault("license") is { Length: > 0 and < 60 } licence ? licence : null;
    }

    // Reads cfg, ini, toml and the simple lines of yml: "key = value", "key: value", sections in brackets as "section/key".
    private static Dictionary<string, string> Settings(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > LongestSettings) return values;
            foreach (var line in File.ReadLines(file))
                if (Section().Match(line) is { Success: true } head) section = head.Groups[1].Value.Trim() + "/";
                else if (Setting().Match(line) is { Success: true } part) values.TryAdd(section + part.Groups[1].Value, part.Groups[2].Value.Trim('"', '\''));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Then the defaults count.
        return values;
    }

    // The lines "key: value" of a yml whose keys have other signs than letters. A value may stand in quotes, or have a note behind it.
    private static Dictionary<string, string> Lines(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > LongestSettings) return values;
            foreach (var line in File.ReadLines(file).Select(line => line.Trim() + " "))
            {
                int colon = line.IndexOf(": ", StringComparison.Ordinal);
                if (colon <= 0 || line[0] is '#' or ' ') continue;
                var value = line[(colon + 1)..].Trim();
                if (value.Length > 0 && value[0] is '"' or '\'' && value.IndexOf(value[0], 1) is > 0 and var end) value = value[1..end];
                else if (value.IndexOf(" #", StringComparison.Ordinal) is > 0 and var note) value = value[..note].TrimEnd();
                values.TryAdd(line[..colon].Trim(), value);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Then the defaults count.
        return values;
    }

    private static string Native(string path) => path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

    // Work folders such as "_rollback" hold old copies.
    private static string[] Subfolders(string folder, List<string> problems)
    {
        try
        {
            return Directory.Exists(folder) ? [.. Directory.GetDirectories(folder).Where(inner => Path.GetFileName(inner)[0] is not ('_' or '.' or '$'))
                .Order(StringComparer.OrdinalIgnoreCase)] : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{folder} could not be read.");
            return [];
        }
    }

    private static FileInfo[] Files(string folder, List<string> problems)
    {
        try { return Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles() : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{folder} could not be read.");
            return [];
        }
    }

    [GeneratedRegex(@"^\s*\[([^\]]+)\]\s*$")] private static partial Regex Section();
    [GeneratedRegex(@"^\s*([\w.-]+)\s*(?:=|:\s)\s*(.*?)\s*$")] private static partial Regex Setting();
}
