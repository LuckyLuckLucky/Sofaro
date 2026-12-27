using System.Diagnostics;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

// The shader cache of an emulator: whole entries of its folders, how many files they are and how large.
public sealed record ShaderCache(string[] Entries, int Files, long Bytes);

/// <summary>Takes the shader cache of an emulator away and finds its folder for patches. After Lumen 1.5 (EmuTools.cs). Only what the emulator makes again by
/// itself, and never what it calls "transferable": that one is collected over many hours of playing.</summary>
public sealed partial class EmulatorTools(EmulatorSetup setup, UserFolders user)
{
    // {home} is the folder with the settings. "*" is any one folder. Files: only the files with such names, because other things lie beside them.
    private static readonly (string Emulator, string Folder, bool Files)[] Caches =
    [
        ("Dolphin", "{home}/Cache/Shaders", false),
        ("Cemu", "{home}/shaderCache/precompiled", false), ("Cemu", "{home}/shaderCache/driver", false),
        ("Azahar", "{home}/shaders/*/pipeline", false), ("Azahar", "{home}/shaders/*/precompiled", false),
        ("PPSSPP", "{home}/PSP/SYSTEM/CACHE", false),
        ("Vita3K", "{dir}/cache/shaders", false), ("Vita3K", "{home}/cache/shaders", false),
        ("RPCS3", "{dir}/cache/*/shaders_cache", false), ("RPCS3", "{home}/cache/*/shaders_cache", false),
        ("Ryujinx", "{home}/games/*/cache/shader", false),
        ("Xenia Canary", "{dir}/cache/shaders", false),
        ("PCSX2", "{home}/cache", true),
        ("DuckStation", "{dir}/cache", true), ("DuckStation", "{documents}/DuckStation/cache", true), ("DuckStation", "{local}/DuckStation/cache", true)
    ];

    private static readonly (string Emulator, string Folder)[] Patches =
    [
        ("Dolphin", "{home}/GameSettings"), ("Cemu", "{home}/graphicPacks"), ("RPCS3", "{home}/patches"), ("RPCS3", "{dir}/patches"), ("Vita3K", "{dir}/patch"), ("PCSX2", "{home}/patches"),
        ("Ryujinx", "{home}/mods"), ("Azahar", "{home}/load/mods"), ("Xenia Canary", "{dir}/patches"),
        ("DuckStation", "{documents}/DuckStation/patches"), ("DuckStation", "{local}/DuckStation/patches"), ("DuckStation", "{dir}/patches")
    ];

    // A link leads somewhere else, and nothing there belongs to the cache.
    private static readonly EnumerationOptions Own = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
    private static readonly EnumerationOptions Below = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = true };

    // Null: it has none that Sofaro knows.
    public string? PatchFolder(InstalledEmulator emulator) => Patches.Where(one => one.Emulator == emulator.Info.Name).SelectMany(one => Folders(emulator, one.Folder)).FirstOrDefault();

    public ShaderCache Cache(InstalledEmulator emulator)
    {
        List<string> entries = [];
        int files = 0;
        long bytes = 0;
        foreach (var (folder, only) in Caches.Where(one => one.Emulator == emulator.Info.Name).SelectMany(one => Folders(emulator, one.Folder).Select(folder => (folder, one.Files))).DistinctBy(one => one.folder))
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Own))
                {
                    if (only && (entry is not FileInfo || !Shaders().IsMatch(entry.Name))) continue;
                    entries.Add(entry.FullName);
                    foreach (var file in entry is FileInfo one ? [one] : ((DirectoryInfo)entry).EnumerateFiles("*", Below)) (files, bytes) = (files + 1, bytes + file.Length);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Trace.TraceWarning($"Shader cache of {emulator.Info.Name}: {error.Message}"); }
        return new([.. entries], files, bytes);
    }

    // Recycle moves one entry into the recycle bin and says whether it is there. It never deletes.
    public SetupResult Clear(InstalledEmulator emulator, Func<string, long, bool> recycle)
    {
        var name = emulator.Info.Name;
        if (setup.Runs(emulator)) return new(Say.It($"{name} is running. Close it first, because it uses its shader cache."));
        var cache = Cache(emulator);
        int left = cache.Entries.Count(entry => !recycle(entry, cache.Bytes));
        return left == 0 ? new() : new(left == cache.Entries.Length ? Say.It("Nothing could be moved to the recycle bin.") : Say.It("Some files could not be moved to the recycle bin. The others are there."));
    }

    private List<string> Folders(InstalledEmulator emulator, string place)
    {
        var home = setup.HomeOf(emulator);
        if (place.StartsWith("{home}") && home == null) return [];
        var parts = place.Split('/');
        List<string> found = [parts[0] switch { "{home}" => home!, "{documents}" => user.Documents, "{local}" => user.Local, _ => Path.GetDirectoryName(emulator.Program)! }];
        foreach (var part in parts[1..])
            try { found = [.. part == "*" ? found.SelectMany(folder => Directory.GetDirectories(folder, "*", Own)) : found.Select(folder => Path.Combine(folder, part)).Where(IsOwnFolder)]; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
        return found;
    }

    private static bool IsOwnFolder(string folder) => new DirectoryInfo(folder) is { Exists: true } one && (one.Attributes & FileAttributes.ReparsePoint) == 0;

    // "vulkan_shaders.bin", "d3d11_shaders.idx", "vulkan_pipelines.bin". Beside them lie the list of games and the achievements.
    [GeneratedRegex(@"^(vulkan|vk|d3d1[12]|opengl|gl|metal)\w*_(shaders|pipelines|programs)\w*\.(bin|idx)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Shaders();
}
