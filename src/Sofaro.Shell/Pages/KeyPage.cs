using Godot;
using System.Diagnostics;
using Sofaro.Core;

namespace Sofaro.Shell;

// The keyboard. It lies over home, the shelf or the options while something is typed.
internal sealed class KeyPage(Desk desk, KeyBoardScreen paint) : IScreen
{
    private static readonly (HintKey, string)[] SearchKeys = [(HintKey.Accept, "Go to the first game"), (HintKey.Back, "Close")];
    private (HintKey, string)[] typeKeys = [];
    private KeyBoard? board;
    private KeyBoardSide? beside;
    private int[] best = []; // Places in the list of the results beside the keys.
    private bool closed; // Until the press that closed the keyboard is released.
    private Action<string>? done;
    private Action? left;

    internal bool IsOpen => board != null;
    internal bool Blocks => board != null || closed;
    public string Trace => board!.Trace;
    public (HintKey Key, string Label)[]? Hints => board == null ? null : desk.Hints.Current != Hint.Keyboard ? board.View.Hints : board.IsSearch ? SearchKeys : typeKeys;

    // The keys on the screen have their own reading of the buttons. A real keyboard comes through Key, letter by letter.
    public bool Input(Commands command, long at) => true;
    public void Read(Buttons held, long at)
    {
        if (board == null) return;
        var before = board.View;
        var happened = board.Tick(System.Environment.TickCount64, desk.Usable, held, desk.Settings.RepeatDelayMs);
        if (happened != KeyEvent.None || !held.Released && !ReferenceEquals(before, board.View)) desk.Felt(held.Back ? Feel.Back : held.Accept ? Feel.Accept : Feel.Move);
        Typed(board, happened, at);
    }

    internal void Released() => closed = false;
    internal void Interrupt() => board?.Interrupt();
    internal void Draw() => paint.Show(board?.View, beside);

    internal void OpenSearch()
    {
        board = new(new("Search", desk.List.SearchedIn, desk.List.Query, Search: true, Layout: desk.Settings.Keyboard));
        (done, left) = (null, null);
        Beside();
    }

    // Done gets the finished text. Left comes every time, after it.
    internal void Ask(string name, string text, int longest, string help, Action<string> done, Action left, string word = "Save", string question = "Keep the old title?", bool untouched = false, bool secret = false, bool hidden = false)
    {
        board = new(new(name, text == "" ? "Back" : text, text, Layout: desk.Settings.Keyboard, Longest: longest, Clipboard: DisplayServer.ClipboardGet, Done: word, Question: question, Untouched: untouched, Secret: secret, Hidden: hidden));
        typeKeys = [(HintKey.Accept, word), (HintKey.Back, "Cancel")];
        (this.done, this.left) = (done, left);
        beside = new(help, []);
    }

    public void Close()
    {
        if (board == null) return;
        board = null;
        closed = true;
        left?.Invoke();
    }

    // The first results, how many there are, and which keys lead to a game.
    internal void Beside()
    {
        if (board is not { IsSearch: true }) return;
        var list = desk.List;
        best = list.Query == "" ? [] : list.Best(paint.Most(board.View));
        board.Found([.. best.Select(i => list[i].Id)]);
        var number = (list.Query == "" ? list.Searched : list.Count).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        beside = new(list.Query == "" ? (list.Searched == 1 ? "1 game." : $"{number} games.") + " A few letters are enough." : list.Count == 0 ? "No game" : list.Count == 1 ? "1 game" : $"{number} games",
            [.. best.Select(i => (list[i].Title ?? list[i].Id, Consoles.Shown(list[i].Console ?? "")))], list.Next());
    }

    private void Typed(KeyBoard from, KeyEvent happened, long input)
    {
        switch (happened)
        {
            case KeyEvent.Changed when from.IsSearch:
                desk.Home.Search(from.Text, input);
                Beside();
                break;
            case KeyEvent.Result when best.Length > 0:
                int target = best[Math.Clamp(from.View.Result, 0, best.Length - 1)];
                desk.Step(() => desk.List.Move(target - desk.List.Index));
                desk.List.Keep();
                Close();
                desk.Home.DrawList();
                break;
            case KeyEvent.Done:
                done?.Invoke(from.Text);
                Close();
                break;
            case KeyEvent.Close:
                Close();
                break;
        }
    }

    internal void Key(InputEventKey key)
    {
        if (board is not { } to || !desk.Usable) return;
        long input = Stopwatch.GetTimestamp();
        switch (key.Keycode)
        {
            case Godot.Key.Backspace: Typed(to, to.Erase(), input); break;
            case Godot.Key.Delete: Typed(to, to.Delete(), input); break;
            case Godot.Key.Enter or Godot.Key.KpEnter when !key.Echo: Typed(to, to.Enter(), input); break;
            case Godot.Key.Escape when !key.Echo: Typed(to, to.Escape(), input); break;
            case Godot.Key.Left: to.Arrow(-1, 0); break;
            case Godot.Key.Right: to.Arrow(1, 0); break;
            case Godot.Key.Up: to.Arrow(0, -1); break;
            case Godot.Key.Down: to.Arrow(0, 1); break;
            case Godot.Key.V when key.CtrlPressed: Typed(to, to.Type(DisplayServer.ClipboardGet(), System.Environment.TickCount64), input); break;
            default:
                if (key.Unicode >= 32 && key.Unicode != 127 && System.Text.Rune.IsValid((int)key.Unicode))
                    Typed(to, to.Type(char.ConvertFromUtf32((int)key.Unicode), System.Environment.TickCount64), input);
                break;
        }
    }
}
