using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Integrations.Local;

namespace Sofaro.Shell;

// "Copies of your backups" lies over the settings. The folders are looked for beside the screen, a drive can sleep.
internal sealed class CopiesPage(Desk desk) : IScreen
{
    private MirrorMenu? menu;
    private Task<MirrorPlace[]>? looking;

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Selected}/{menu.View.Lines[menu.View.Selected].Value}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    // Null: this run makes no backups, or nobody has asked yet.
    internal string? Row => desk.Saves is { Mirrors: true } saves ? MirrorMenu.Row(saves.CopiesTo, saves.Copies) : null;

    internal void Enter()
    {
        menu = new(desk.Settings);
        bool probe = desk.Probe;
        var folder = desk.Folder;
        looking = Task.Run(() => probe ? [new MirrorPlace("OneDrive", Path.Combine(folder, "cloud"), true)] : Places());
        desk.Layer = this;
        desk.Release();
    }

    private static MirrorPlace[] Places()
    {
        string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var all = Drives();
        var cloud = SyncFolders.Find(home, local, System.Environment.GetEnvironmentVariable, () => all.Select(one => (one.Label, one.Root)));
        // Another drive is a good place too: it is still there when the one with Sofaro breaks.
        var system = Path.GetPathRoot(local);
        return [.. cloud.Select(one => new MirrorPlace(one.Name, one.Folder, true)),
            .. all.Where(one => !string.Equals(one.Root, system, StringComparison.OrdinalIgnoreCase) && !one.Label.StartsWith("Google Drive", StringComparison.OrdinalIgnoreCase)).Select(one => new MirrorPlace(one.Label == "" ? Say.It($"Drive {one.Root[..2]}") : $"{one.Label} ({one.Root[..2]})", one.Root, false))];
    }

    private static (string Label, string Root)[] Drives()
    {
        List<(string, string)> all = [];
        foreach (var drive in DriveInfo.GetDrives())
            try { if (drive is { DriveType: DriveType.Fixed or DriveType.Removable or DriveType.Network, IsReady: true }) all.Add((drive.VolumeLabel, drive.RootDirectory.FullName)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return [.. all];
    }

    public void Close() => (menu, looking) = (null, null);

    public void Tick()
    {
        if (looking is { IsCompleted: true } done)
        {
            looking = null;
            menu!.Take(done.IsCompletedSuccessfully ? done.Result : [], desk.Saves?.CopiesTo);
        }
        menu!.Update(desk.Saves?.Copies, desk.Saves?.Copying == true);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            var (changed, folder) = menu!.Accept();
            if (changed && desk.Saves is { } saves) menu.Chosen(folder, saves.CopyTo(folder));
        }
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
