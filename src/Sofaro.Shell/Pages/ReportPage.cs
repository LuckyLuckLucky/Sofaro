using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// A text file for somebody who helps, to be read here before it is saved. Lies over the settings. Collected beside the screen.
internal sealed class ReportPage(Desk desk, Func<string> version) : IScreen
{
    private const int LastStarts = 60;
    private ReportMenu? menu;
    private Task<(TransferPlace[], ReportPart[])>? collecting;
    private CancellationTokenSource? stop;

    // The names of the parts say nothing about the player, and neither do the lines in them after the cleaning. Test runs trace only the names.
    public string Trace => $"Settings,{menu!.View.Heading}/{(menu.View.Back == "Report" ? menu.View.Selected : menu.View.Trace)}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    internal void Enter()
    {
        menu = new(desk.Settings);
        Collect();
        desk.Layer = this;
        desk.Release();
    }

    private void Collect()
    {
        stop?.Cancel();
        stop = new();
        var (view, folder, settings, names, token, probe) = (desk.Games.View, desk.Folder, desk.Settings, menu!.Names, stop.Token, desk.Probe);
        string logs = Path.Combine(desk.Folder, "logs"), about = version();
        string picture = $"{RenderingServer.GetCurrentRenderingDriverName()} ({RenderingServer.GetCurrentRenderingMethod()}), {RenderingServer.GetVideoAdapterName()}, {DisplayServer.WindowGetSize()}";
        string[] messages = [.. new[] { desk.Warning, desk.Store.Message, desk.Games.Message, desk.Saves?.Message, desk.Renderer.Note }.OfType<string>()];
        var pc = desk.Games.LookAtPc(token);
        collecting = Task.Run(async () =>
        {
            var places = TransferPage.Places(folder, probe);
            var library = view.All; // Also a hidden game can stand in the messages, and its names have to be taken out.
            var found = library.Installations.ToLookup(i => view.Resolve(i.GameId), StringComparer.Ordinal);
            var clean = new ReportCleaner([System.Environment.UserName, Path.GetFileName(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile))], System.Environment.MachineName,
                library.Games.Select(game => new ReportName(game.Shown, [game.Id], [game.Title, game.UserTitle ?? "", .. found[game.Id].SelectMany(Names)])), hide: !names);
            string[] Clean(IEnumerable<string> lines) => [.. lines.Select(line => { token.ThrowIfCancellationRequested(); return clean.Clean(line); })];

            var facts = new PcMenu(settings);
            // It goes through the folders of all PC games. The rest of the report does not wait for a drive that sleeps.
            bool late = await Task.WhenAny(pc, Task.Delay(TimeSpan.FromSeconds(10), token)).ConfigureAwait(false) != pc;
            try { if (late) facts.Fail(); else facts.Take(await pc.ConfigureAwait(false)); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) { facts.Fail(); }
            var newest = LogFile.Files(logs);
            var starts = new DirectoryInfo(folder).GetFiles("launch-*.jsonl").OrderByDescending(file => file.Name, StringComparer.Ordinal).Take(2).Reverse().SelectMany(file => ReportFile.End(file.FullName, LastStarts)).TakeLast(LastStarts).Select(ReportFile.Start);
            ReportPart[] parts =
            [
                new("Sofaro", Clean([$"Version {about}", $"Picture: {picture}", $"Windows {System.Environment.OSVersion.Version}, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30} GB memory", .. messages])),
                new("This PC", PcMenu.Report(facts.View.Lines, clean.Clean)),
                new("Settings", Clean(SettingsTransfer.Lines(settings))),
// Only numbers and the names of consoles, so nothing has to be taken out.
                                new("Library", [.. library.Installations.GroupBy(i => (i.Source, i.State)).OrderBy(group => group.Key.Source, StringComparer.Ordinal).ThenBy(group => group.Key.State).Select(group => $"{group.Key.Source}, {group.Key.State}: {group.Count()}")
                    .Concat(view.Games.Games.CountBy(Consoles.Of).Select(one => $"{one.Key}: {one.Value} {(one.Value == 1 ? "game" : "games")}"))]),
                new("Last starts of games", Clean(starts)),
                new("Messages of this run", newest.Length > 0 ? Clean(ReportFile.End(newest[0])) : []),
                new("Messages of the run before", newest.Length > 1 ? Clean(ReportFile.End(newest[1])) : [])
            ];
            return (places, parts);
        }, token);

        // What a place of a game is called: its title there, its folder and its file.
        static IEnumerable<string> Names(StoredInstallation i) => [i.Title, Path.GetFileName(i.Folder.TrimEnd('\\', '/')), i.SourceKey.Contains('\\') ? Path.GetFileNameWithoutExtension(i.SourceKey) : ""];
    }

    public void Close()
    {
        stop?.Cancel();
        (menu, collecting, saving, stop) = (null, null, null, null);
    }

    public void Tick()
    {
        if (saving is { Task.IsCompleted: true } saved)
        {
            saving = null;
            menu!.Say(saved.Folder, saved.Task.Result == null ? "Not saved" : "Saved", saved.Task.Result is { } name ? $"The file is called {name}." : "Nothing can be written there right now.");
        }
        if (collecting is not { IsCompleted: true } done) return;
        collecting = null;
        if (done.IsCompletedSuccessfully) menu!.Take(done.Result.Item1, done.Result.Item2);
        else if (!done.IsCanceled)
        {
            GD.PushError($"Report: {done.Exception?.InnerException}");
            menu!.Fail();
        }
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            var (folder, changed) = menu!.Accept();
            if (folder != null) Save(folder);
            else if (changed) Collect();
        }
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }

    // On a worker, a stick can sleep.
    private void Save(string folder)
    {
        if (saving != null) return;
        var parts = menu!.Parts;
        menu.Say(folder, "Saving…", "");
        saving = (folder, Task.Run(() =>
        {
            try { return Path.GetFileName(ReportFile.Write(folder, parts, DateTime.Now)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }));
    }
    private (string Folder, Task<string?> Task)? saving;
}
