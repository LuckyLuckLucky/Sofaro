using Godot;
using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Integrations.Mods;

namespace Sofaro.Shell;

// The mods of one game. It lies over its options. Everything on the disk happens beside the screen.
internal sealed class ModsPage(Desk desk, KeyPage keys) : IScreen
{
    private ModsMenu? menu;
    private ModScan? scan;
    private string game = "", place = "";
    private string[] others = [];
    private Action left = () => { }; // The options show how many are on.
    private (ModWish Wish, Task<(ModScan? Scan, string? Problem, string? Unsaved)> Task)? working;

    public string Trace => $"Options,Mods/{menu!.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool Asks => menu?.Asks == true;

    internal void Enter(string id, string folder, string[] others, ModScan found, Action left)
    {
        (game, place, this.others, scan, this.left) = (id, folder, others, found, left);
        menu = new(desk.Settings, desk.List.Current.Title ?? desk.List.Current.Id, found.Mods, desk.Games.ModSets.Of(id));
        desk.Layer = this;
        desk.Release();
    }

    // What has begun goes on to its end.
    public void Close() => (menu, scan, working) = (null, null, null);

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Change != 0) menu!.Section(command.Change);
        else if (command.Reset) menu!.Reset();
        else if (command.Accept && menu!.Accept() is { } wish)
        {
            if (wish is { Work: ModWork.Save, Set: null })
                keys.Ask(Say.It("Name of the set"), menu.Suggested, ModsMenu.LongestName, Say.It("Under this name the mods that are on now can be brought back."),
                    text => { if (menu?.Named(text) is { } named) Start(named); }, () => { }, question: Say.It("Keep the old name?"));
            else Start(wish);
        }
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
            left();
        }
        return true;
    }

    private void Start(ModWish wish)
    {
        var (id, folder, others, seen, mods, sets, saves) = (game, place, this.others, scan!, desk.Games.Mods, desk.Games.ModSets, desk.Saves);
        working = (wish, Task.Run<(ModScan?, string?, string?)>(async () =>
        {
            string? problem = null;
            if (wish.Work == ModWork.Switch)
            {
                // Mods can change a save for good, so there is one from before.
                bool told = sets.Saved(id);
                if ((!told || wish.Set != null) && !wish.WithoutBackup)
                {
                    var result = saves == null ? null : await saves.Before(id).ConfigureAwait(false);
                    if (ModSaves.Reason(saves != null, result, told) is { } reason) return (null, null, reason);
                }
                var done = mods.Switch(id, seen, wish.On);
                problem = done.Problem ?? (done.Left is { } left ? Say.It($"Left alone, because it was changed meanwhile: {string.Join(", ", left)}.") : null);
                if (done.Problem == null) sets.Remember(id);
            }
            else if (!(wish.Work == ModWork.Save ? sets.Save(id, new(wish.Set!, wish.On)) : sets.Forget(id, wish.Set!))) problem = Say.It("This could not be saved. Try it again.");
            var (now, unread) = mods.Look(id, folder, others);
            return (now, problem ?? unread, null);
        }));
    }

    public void Tick()
    {
        if (working is not { Task.IsCompleted: true } ended) return;
        working = null;
        if (!ended.Task.IsCompletedSuccessfully)
        {
            GD.PushError($"Mods: {ended.Task.Exception!.InnerException!.GetType().Name}");
            menu!.Answer(ended.Wish, Say.It("It did not work. Try it again."));
            return;
        }
        var (now, problem, unsaved) = ended.Task.Result;
        if (unsaved != null)
        {
            menu!.AskWithout(ended.Wish, unsaved);
            return;
        }
        // Without a new look the old one stays on the screen. A switch compares it with the disk before it moves anything.
        scan = now ?? scan;
        menu!.Take(scan!.Mods, desk.Games.ModSets.Of(game));
        menu.Answer(ended.Wish, problem);
    }
}
