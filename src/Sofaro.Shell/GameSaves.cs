using Godot;
using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// The backups of this run. Only the exported program without any switch looks at the real saves of this PC.
internal static class GameSaves
{
    private const string Switch = "--save-root=";

    // A test names a folder of its own below the folder for temporary files, and then every folder of the user lies in it too.
    internal static SaveCare? Create(string[] args, string profile, Func<string, SaveGame?> find, Func<string, string> resolve)
    {
        if (!OperatingSystem.IsWindows()) return null; // The list of running programs exists only there.
        string root;
        Func<string, string?> variable;
        if (args.Length == 0 && !OS.HasFeature("editor")) (root, variable) = (Path.Combine(profile, "save-backups"), name => OperatingSystem.IsWindows() ? SaveVariables.Find(name) : null);
        else if (args.FirstOrDefault(a => a.StartsWith(Switch, StringComparison.Ordinal))?[Switch.Length..] is { Length: > 0 } test && InTemp(test) && InTemp(profile))
            (root, variable) = (Path.Combine(Path.GetFullPath(test), "backups"),
                name => name is "APPDATA" or "LOCALAPPDATA" or "DOCUMENTS" or "PUBLIC" ? Path.Combine(Path.GetFullPath(test), "user", name) : "");
        else return null;
        SaveDisk disk = new(RealFolder.Of);
        return new(new(root, Path.Combine(profile, "backups-due"), new(variable), disk, RunningPrograms.List, TimeProvider.System, new KnownSavePlaces(variable))
            { Mirror = new(disk, root, Path.Combine(profile, "backup-copies.json"), PictureFolder.Of(System.Environment.MachineName)) }, find) { Log = GD.Print, Resolve = resolve };
    }

    private static bool InTemp(string folder) =>
        Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase);
}
