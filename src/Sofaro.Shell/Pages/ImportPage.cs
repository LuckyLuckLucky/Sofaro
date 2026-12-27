using Sofaro.Application;
using Sofaro.Core;

namespace Sofaro.Shell;

// What is taken over from Lumen. It lies over the settings while it is open.
internal sealed class ImportPage(Desk desk) : IScreen
{
    private LumenMenu? lumen;
    private (long At, (int Done, int Total)? Covers) counted;

    internal bool IsOpen => lumen != null;
    internal Action Taken = () => { }; // The settings are other ones now.
    public string Trace => $"Settings,{lumen!.Trace}";
    public SettingsView? Rows => lumen!.View;
    public (HintKey Key, string Label)[]? Hints => lumen!.View.Hints;
    public bool Covers => true;

    internal void Enter()
    {
        if (desk.Games.Lumen(desk.Playnite) is not { } job) return;
        lumen = new()
        {
            Read = ReadLibrary,
            Start = (answers, names) => job.Start(desk.Store, answers, names, Played())
        };
        desk.Layer = this;
        // What is there from the last visit was already taken over.
        if (job.State?.Stage == LumenStage.Done) ReadLibrary();
    }

    // Reads Playnite's library, if there is one.
    internal void ReadLibrary() => desk.Games.Lumen(desk.Playnite)?.Read(desk.Settings, Played());

    private HashSet<string> Played() => desk.Sessions.PlayedGames().Select(desk.Games.View.Resolve).ToHashSet(StringComparer.Ordinal);

    public void Close() => lumen = null;

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) lumen!.Move(command.Direction);
        else if (command.Change != 0) lumen!.Change(command.Change);
        else if (command.Page != 0) lumen!.Section(command.Page);
        else if (command.Reset) lumen!.Reset();
        else if (command.Accept) lumen!.Accept();
        else if (command.Back && !lumen!.Back()) desk.Lift();
        return true;
    }

    // Also after the settings were closed in the middle of an import.
    internal void Poll() => desk.Games.Lumen(desk.Playnite)?.Poll(desk.Games.Searching, desk.Settings, Played, taken =>
    {
        desk.Games.Refresh();
        // Also when there was nothing to take over. Otherwise home would offer it for ever.
        OwedSettings.Settle(desk.Store, taken);
        Look.Use(desk.Settings);
        Taken();
    });

    // What the row in the settings says.
    internal string? Row()
    {
        // New at most twice a second, not for every picture.
        if (System.Environment.TickCount64 - counted.At >= 500) counted = (System.Environment.TickCount64, desk.Games.Copied);
        if (desk.Games.Lumen(desk.Playnite)?.State is not { } state) return null;
        int open = LumenMenu.Open(state.Plan);
        return counted.Covers is { } c ? System.FormattableString.Invariant($"{c.Done:N0} of {c.Total:N0} covers") : state.Stage == LumenStage.Done ? "Imported"
            : open > 0 ? open == 1 ? "1 question" : $"{open} questions" : "Open";
    }

    public void Tick()
    {
        var job = desk.Games.Lumen(desk.Playnite);
        lumen?.Update(job!.Reading || job.State == null ? new(LumenStage.Reading) : job.Busy.IsCompleted ? job.State with { Copied = counted.Covers?.Done } : job.State with { Stage = LumenStage.Working });
    }
}
