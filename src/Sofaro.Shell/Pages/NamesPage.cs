using Sofaro.Core;

namespace Sofaro.Shell;

// "Names to check". It lies over the settings with all of them, or over the options with the one game.
internal sealed class NamesPage(Desk desk, KeyPage keys) : IScreen
{
    private NamesMenu? menu;
    private ChoiceKey? only;
    private NameEntry[]? taken;
    private (ChoiceKey Key, Task<NameHit[]?> Hits)? looking;
    private CancellationTokenSource stop = new(); // A list that is being loaded ends with the screen.
    private Action left = () => { };

    public string Trace => $"{desk.Screen},{menu!.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool Wide => true; // Two names beside each other, and both have to be read whole.

    internal void Enter() => Open(desk.Games.Names?.Open ?? [], "Settings", null, () => { });

    // For the game that is shown. Left comes when the player goes back.
    internal void Enter(Action left)
    {
        if (desk.List.Count == 0 || desk.Games.Names is not { } names) return;
        var id = desk.List.Current.Id;
        if ((names.Of(id) ?? NamesList.Of(desk.Games.View.Library, names.Finding(id))) is { } entry) Open([entry], "Options", entry.Key, left);
    }

    private void Open(NameEntry[] open, string from, ChoiceKey? only, Action left)
    {
        (this.only, this.left, taken, looking) = (only, left, desk.Games.Names?.Open, null);
        var present = only is { } key ? desk.Games.View.Library.Choices.FirstOrDefault(choice => choice.Key == key) : null;
        stop = new();
        menu = new(open, from, present) { Answer = Answer, TakeBack = TakeBack, Type = Type, Online = desk.Settings.LookUpGames };
        desk.Layer = this;
    }

    public void Close()
    {
        stop.Cancel();
        (menu, looking) = (null, null);
    }

    private bool Answer(NameEntry shown, NameHit? hit)
    {
        // Without a library that is saved the answer would be gone after closing.
        if (!desk.Games.Saves) return false;
        var today = DateOnly.FromDateTime(DateTime.Now);
        desk.Games.Edit(library =>
        {
            var old = library.Choices.FirstOrDefault(choice => choice.Key == shown.Key);
            return LibraryEdits.Answer(library, hit == null ? NameRules.None(shown, old, today) : NameRules.Take(shown, hit, old, today));
        });
        return true;
    }

    private bool TakeBack(ChoiceKey key, string? entry, string asked)
    {
        if (!desk.Games.Saves) return false;
        desk.Games.Edit(library => LibraryEdits.Unanswer(library, key, entry, asked));
        return true;
    }

    private void Type(NameEntry entry) => keys.Ask("Look for", entry.Title, LibraryEdits.LongestTitle,
        $"Another name to look for{(entry.Console == null ? "" : $" in the list of {entry.Console}")}. The title of the game stays as it is.",
        text =>
        {
            looking = (entry.Key, entry.Console == null ? Task.FromResult<NameHit[]?>(null) : desk.Games.Typed(entry.Console, text, desk.Settings.LookUpGames, stop.Token));
            menu?.Looking(entry.Key);
        }, () => { }, "Look", "Stop looking for another name?", untouched: true);

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Change != 0) menu!.Change(command.Change);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Reset) menu!.Reset();
        else if (command.Accept) menu!.Accept();
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            left();
        }
        return true;
    }

    public void Tick()
    {
        if (menu == null) return;
        menu.Trouble(desk.Games.Unsaved);
        if (looking is { Hits.IsCompleted: true } done)
        {
            looking = null;
            menu.Typed(done.Key, done.Hits.IsCompletedSuccessfully ? done.Hits.Result : null);
        }
        if (desk.Games.Names?.Open is not { } open || ReferenceEquals(open, taken)) return;
        taken = open;
        menu.Update(only is { } one ? [.. open.Where(entry => entry.Key == one)] : open);
    }
}
