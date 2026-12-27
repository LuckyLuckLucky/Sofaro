using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// The settings as a file for another PC, and back. Lies over the settings. The drives are looked at beside the screen, one can sleep.
internal sealed class TransferPage(Desk desk) : IScreen
{
    private TransferMenu? menu;
    private Task<(TransferPlace[], TransferFile[])>? looking;
    internal Action Taken = () => { }; // The settings are other ones now.

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    internal void Enter()
    {
        menu = new(desk.Settings);
        Look();
        desk.Layer = this;
        desk.Release();
    }

    private void Look() => looking = Task.Run(() =>
    {
        var places = Places(desk.Folder, desk.Probe);
        return (places, SettingsTransfer.Find(places));
    });

    // Test runs save into their own folder, never into the documents of the player. On a worker.
    internal static TransferPlace[] Places(string profile, bool probe)
    {
        string documents = probe ? profile : System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments);
        return [.. documents == "" ? [] : new[] { new TransferPlace("Documents", documents) }, .. probe ? [] : Sticks()];
    }

    private static IEnumerable<TransferPlace> Sticks()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            TransferPlace? stick = null;
            try { if (drive is { DriveType: DriveType.Removable, IsReady: true }) stick = new($"the stick {drive.Name.TrimEnd('\\', '/')}", drive.RootDirectory.FullName); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (stick != null) yield return stick;
        }
    }

    public void Close() => (menu, looking, working) = (null, null, null);

    public void Tick()
    {
        Finish();
        if (looking is not { IsCompleted: true } done) return;
        looking = null;
        if (done.IsCompletedSuccessfully) menu!.Take(done.Result.Item1, done.Result.Item2);
        else menu!.Take([], []);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            var (order, path) = menu!.Accept();
            if (order == TransferOrder.Save) Save(path);
            else if (order == TransferOrder.Take) TakeOver(path);
        }
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }

    // All of it on a worker: a stick can sleep, and the picture must not wait for it.
    private void Save(string folder)
    {
        if (working != null) return;
        var now = desk.Settings;
        menu!.Say(folder, "Saving…", "");
        working = (folder, Task.Run(() =>
        {
            try { return new Done("Saved", $"The file is called {Path.GetFileName(SettingsTransfer.Write(folder, now, DateTime.Now))}."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new Done("Not saved", "Nothing can be written there right now."); }
        }));
    }

    private void TakeOver(string path)
    {
        if (working != null) return;
        var (now, folder) = (desk.Settings, desk.Folder);
        menu!.Say(path, "Reading…", "");
        working = (path, Task.Run(() =>
        {
            if (SettingsTransfer.Read(path, now) is not { } next) return new Done("Not possible", "This file has no settings of Sofaro, or those of a newer one.");
            try
            {
                var old = Path.Combine(folder, "settings-before");
                Directory.CreateDirectory(old);
                return new Done("Taken over", $"Your settings from before are kept in the folder \"settings-before\" of Sofaro, as {Path.GetFileName(SettingsTransfer.Write(old, now, DateTime.Now))}.", next);
            }
            // Without the way back nothing is changed.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new Done("Not taken over", "Your settings of today could not be kept, so nothing was changed."); }
        }));
    }

    private sealed record Done(string Value, string Help, Settings? Next = null);
    private (string Path, Task<Done> Task)? working;

    // The page is still open, so the player sees what happens.
    private void Finish()
    {
        if (working is not { Task.IsCompleted: true } done) return;
        working = null;
        var (value, help, next) = done.Task.Result;
        if (next != null)
        {
            desk.Store.Change(next);
            desk.Store.Flush();
            Sofaro.Shell.Look.Use(desk.Settings);
            Taken();
            // They hold until Sofaro closes, and then they are gone.
            if (desk.Store.Message is { } problem) (value, help) = ("Only for now", problem);
        }
        menu!.Say(done.Path, value, help);
        if (value == "Saved") Look();
    }
}
