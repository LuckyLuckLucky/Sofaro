using System.Diagnostics;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// Looks at what games need from Windows. Only reads, and never on the main thread: a drive can sleep.
public static class PcLook
{
    private const int Deepest = 3, MostFolders = 2000;
    private static readonly string[] RuntimeFiles = ["msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll"];

    // Games: the title and folder of every PC game that is there.
    [SupportedOSPlatform("windows")]
    public static PcFacts Read(IReadOnlyList<(string Title, string Folder)> games, CancellationToken stop)
    {
        string wide = Environment.GetFolderPath(Environment.SpecialFolder.System), narrow = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        var drives = games.Select(game => Path.GetPathRoot(game.Folder)).OfType<string>().Where(root => root.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(Free).OfType<PcDrive>().ToArray();
        return new(VersionOf(Path.Combine(wide, RuntimeFiles[0])), VersionOf(Path.Combine(narrow, RuntimeFiles[0])), File.Exists(Path.Combine(wide, "vulkan-1.dll")),
            // Nearly all of those games are 32-bit programs.
            File.Exists(Path.Combine(narrow, "d3dx9_43.dll")), WebVideo.Available(), GraphicsCard.Names(), drives, Old(games, wide, narrow, stop));
    }

    // An older copy beside the program is taken before the one of Windows, and what was built for a newer one then ends at once.
    internal static PcOldFile[] Old(IReadOnlyList<(string Title, string Folder)> games, string wide, string narrow, CancellationToken stop, Func<string, Version?>? versionOf = null)
    {
        versionOf ??= VersionOf;
        var system = new[] { (Wide: true, Folder: wide), (Wide: false, Folder: narrow) }
            .SelectMany(one => RuntimeFiles.Select(file => (Key: (one.Wide, file), Version: versionOf(Path.Combine(one.Folder, file))))).ToDictionary(one => one.Key, one => one.Version);
        List<PcOldFile> found = [];
        foreach (var (title, folder) in games)
            foreach (var file in RuntimeIn(folder, stop))
                if (IsWide(file) is { } bits && Path.GetFileName(file).ToLowerInvariant() is var name && system[(bits, name)] is { } ours &&
                    versionOf(file) is { Major: 14 } version && version < ours && version < PcMenu.LeastRuntime)
                {
                    found.Add(new(title, name, version));
                    break;
                }
        return [.. found];
    }

    private static IEnumerable<string> RuntimeIn(string folder, CancellationToken stop)
    {
        var open = new Queue<(string Folder, int Depth)>([(folder, 0)]);
        for (int seen = 0; open.TryDequeue(out var at) && seen < MostFolders; seen++)
        {
            stop.ThrowIfCancellationRequested();
            foreach (var name in RuntimeFiles) if (Path.Combine(at.Folder, name) is var file && File.Exists(file)) yield return file;
            if (at.Depth == Deepest) continue;
            string[] inner;
            // A link can lead back to a folder above it.
            try { inner = [.. new DirectoryInfo(at.Folder).EnumerateDirectories().Where(one => !one.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(one => one.FullName)]; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var one in inner) open.Enqueue((one, at.Depth + 1));
        }
    }

    private static PcDrive? Free(string root)
    {
        try { return new(root.TrimEnd('\\', '/'), new DriveInfo(root).AvailableFreeSpace); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static Version? VersionOf(string file)
    {
        try { return FileVersionInfo.GetVersionInfo(file) is { FileMajorPart: > 0 } info ? new(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // From the head of the file. Null when it is no program file for a PC of today.
    internal static bool? IsWide(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream);
            stream.Position = 0x3C;
            int head = reader.ReadInt32();
            if (head is <= 0 or > 4096) return null;
            stream.Position = head;
            if (reader.ReadUInt32() != 0x00004550) return null;
            return reader.ReadUInt16() switch { 0x8664 => true, 0x014C => false, _ => null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
