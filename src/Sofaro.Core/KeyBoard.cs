using System.Globalization;

namespace Sofaro.Core;

// Written into the settings. Never rename one.
public enum KeyLayout { Abc, Qwerty, Qwertz }

public enum Capitals { Off, Once, Locked }

// What happened in this frame. Changed: the text is another one. Close: away without a new text. Done: the text counts.
// Result: the selected game of the results was chosen.
public enum KeyEvent { None, Changed, Close, Done, Result }

// Hidden: a code. The others in the room see only dots.
// Secret: a key. No capital by itself, a trace never holds it, and what was copied can be pasted with the first press.
// Search: letters search at once, the results stand on the right, and capitals and accents do not matter.
public sealed record KeyBoardSetup(string Title, string Back, string Text = "", bool Search = false, KeyLayout Layout = KeyLayout.Abc,
    int Longest = 120, Func<string?>? Clipboard = null, string Done = "Save", string Question = "Keep the old title?", bool Untouched = false, bool Secret = false, bool Hidden = false);

// Everything the screen draws. A new object means something changed. Result is the selected one, or -1. Choices are the variants
// of a held letter. Question is asked before a changed text is thrown away.
public sealed record KeyBoardView(string Title, string Back, string Text, int Cursor, string[][] Rows, int Row, int Column, int Result,
    Capitals Capitals, bool Signs, string[] Choices, int Choice, string? Question, bool Yes, bool Full, (HintKey Key, string Label)[] Hints);

// The keyboard for a controller, without a picture. One Tick per frame with what is held; times are milliseconds of one steady clock.
// A real keyboard types into the same text through Type, Erase and MoveCursor.
public sealed class KeyBoard
{
    public const int HoldMs = 450, TwiceMs = 400;
    public const string Paste = "Paste";
    private const int RepeatMs = 100, FullMs = 1500;

    private static readonly string[][] Abc = Split("abcdefg", "hijklmn", "opqrstu", "vwxyz-'", "1234567", "890.:!&"),
        Qwerty = Split("1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm-.:"), Qwertz = Split("1234567890", "qwertzuiop", "asdfghjkl'", "yxcvbnm-.:"),
        SignRows = Split(".,:;!?&", "'\"()[]/", "+-=*#@%", "_~|<>^°", "€$£¥©®™");

    private static readonly Dictionary<char, string> Variants = new()
    {
        ['a'] = "aäàáâåæã", ['c'] = "cç", ['e'] = "eéèêë", ['i'] = "iíìîï", ['n'] = "nñ", ['o'] = "oöóòôøœõ", ['s'] = "sß", ['u'] = "uüúùû", ['y'] = "yýÿ"
    };

    private readonly KeyBoardSetup setup;
    private readonly string original;
    private string text;
    private int cursor, row, column, result = -1;
    private bool signs, closing, yes;
    private Capitals capitals;
    private string[] choices = [];
    private IReadOnlyList<string> results = [];
    private int choice;
    // Buttons
    private Buttons last;
    private bool waiting = true; // The press that opened it types nothing.
    private long repeatAt, acceptSince, capitalsAt = long.MinValue / 2, fullUntil;
    private bool letterHeld, menuArmed;

    public KeyBoardView View { get; private set; }
    public bool IsSearch => setup.Search;

    // For screen.csv.
    public string Trace => $"Keys,{(setup.Search ? "Search" : "Title")}/{(setup.Secret ? $"{text.Length} signs" : text)}/{(closing ? yes ? "Yes" : "Keep" : result >= 0 ? $"Result {result}" : setup.Secret && View.Rows[row][column] != Paste ? "a key" : View.Rows[row][column])}";
    public string Text => text;
    private bool Begins => !setup.Search && !setup.Secret && text.Length == 0; // A title begins with a capital.
    public bool Changed => text != original;

    // The games beside the keys, by their ids. The selected one stays selected when others come or go: an import must not put
    // another game under the thumb. If it is gone, the selection goes back to the key.
    public void Found(IReadOnlyList<string> ids)
    {
        var chosen = result >= 0 ? results[result] : null;
        results = ids;
        int next = -1;
        for (int i = 0; i < ids.Count && chosen != null; i++) if (ids[i] == chosen) next = i;
        if (next == result) return;
        result = next;
        Build();
    }

    public KeyBoard(KeyBoardSetup setup)
    {
        this.setup = setup;
        text = original = setup.Text.Length > setup.Longest ? setup.Text[..Fits(setup.Text, setup.Longest)] : setup.Text;
        cursor = text.Length;
        // The middle of the first row, so every key is close.
        (row, column) = setup.Layout == KeyLayout.Abc ? (0, 3) : (1, 4);
        if (Begins) capitals = Capitals.Once;
        if (setup.Secret && !string.IsNullOrWhiteSpace(setup.Clipboard?.Invoke())) (signs, row, column) = (true, 0, 0);
        View = null!;
        Build();
    }

    // Enter on a real keyboard. In the search it takes the first result, if none is selected.
    public KeyEvent Enter()
    {
        if (closing) return yes ? KeyEvent.Close : Stay();
        if (!setup.Search) return Finish();
        if (results.Count == 0) return KeyEvent.None;
        result = Math.Max(result, 0);
        Build();
        return KeyEvent.Result;
    }

    // A text that nobody touched is not the player's. A title that was too long for the keys would be saved without its end.
    // To look for a name again it is good enough.
    private KeyEvent Finish() => Changed || setup.Untouched ? KeyEvent.Done : KeyEvent.Close;

    // Escape on a real keyboard.
    public KeyEvent Escape() => closing ? Stay() : GoBack();

    // Arrows on a real keyboard: left and right belong to the cursor, up and down to the results.
    public void Arrow(int x, int y)
    {
        if (closing && x + y != 0) yes = x + y > 0;
        else if (y != 0 && results.Count > 0 && (y > 0 || result >= 0)) result = result + y;
        else if (x != 0) { MoveCursor(x); return; }
        result = Math.Min(result, results.Count - 1);
        Build();
    }

    private KeyEvent Stay()
    {
        (closing, waiting) = (false, true);
        Build();
        return KeyEvent.None;
    }

    private static string[][] Split(params string[] rows) => [.. rows.Select(r => r.Select(c => c.ToString()).ToArray())];

    private string[][] Rows
    {
        get
        {
            if (!signs) return setup.Layout switch { KeyLayout.Qwerty => Qwerty, KeyLayout.Qwertz => Qwertz, _ => Abc };
            return !setup.Search && !string.IsNullOrWhiteSpace(setup.Clipboard?.Invoke()) ? [[Paste, .. SignRows[0][1..]], .. SignRows[1..]] : SignRows;
        }
    }

    // A controller vanished or another window came to the front. The text stays, what is held means nothing any more.
    public void Interrupt()
    {
        waiting = true;
        menuArmed = false;
        if (letterHeld) Let();
    }

    public KeyEvent Tick(long now, bool active, Buttons b, int repeatDelay)
    {
        if (fullUntil != 0 && now >= fullUntil)
        {
            fullUntil = 0;
            Build();
        }
        if (!active) { Interrupt(); return KeyEvent.None; }
        if (waiting)
        {
            waiting = !b.Released;
            last = b;
            return KeyEvent.None;
        }
        var before = last;
        last = b;
        // View and Menu together switch to the game. Menu alone counts when it is let go.
        if (b.Start && !before.Start) menuArmed = !b.View;
        if (b.View) menuArmed = false;
        if (!b.Start && before.Start && menuArmed)
        {
            menuArmed = false;
            if (closing) return KeyEvent.None;
            choices = [];
            return setup.Search ? KeyEvent.Close : Finish();
        }
        if (closing) return Answer(b, before);
        (int x, int y) = Direction(b);
        bool turned = (x, y) != Direction(before);
        if (letterHeld)
        {
            // Only its variants, letting go and Back count now. Everything else would move the letter away from the cursor.
            if (!b.Accept) Let();
            else if (b.Back && !before.Back) return GoBack();
            else if (choices.Length == 0) { if (now - acceptSince >= HoldMs) Open(); }
            else if (x != 0 && (turned || now >= repeatAt))
            {
                repeatAt = now + (turned ? repeatDelay : RepeatMs);
                return Choose(x);
            }
            return KeyEvent.None;
        }
        if (b.Back && !before.Back) return GoBack();
        if (b.Accept && !before.Accept) return Accept(now);
        // New presses first, so a button counts while the stick is still tilted.
        if (b.North && !before.North) return Space(now);
        if (b.Trigger != 0 && before.Trigger != b.Trigger)
        {
            if (b.Trigger > 0) Layer();
            else if (!setup.Search) Shift(now);
            return KeyEvent.None;
        }
        bool held = b.West || b.Delete || b.Shoulder != 0, first = (b.West, b.Delete, b.Shoulder) != (before.West, before.Delete, before.Shoulder);
        if (held && (first || (x, y) == (0, 0) && now >= repeatAt))
        {
            repeatAt = now + (first ? repeatDelay : RepeatMs);
            if (b.Shoulder == 0) return Erase();
            MoveCursor(b.Shoulder);
        }
        else if ((x, y) != (0, 0) && (turned || now >= repeatAt))
        {
            repeatAt = now + (turned ? repeatDelay : RepeatMs);
            Move(x, y);
        }
        return KeyEvent.None;
    }

    // Up and down win, so a diagonal never types in another column.
    private static (int, int) Direction(Buttons b) => (b.Y == 0 ? b.X : 0, b.Y);

    // Text

    // Also for a real keyboard and for pasted text. Everything goes to the cursor, as far as there is room.
    public KeyEvent Type(string typed, long now = 0)
    {
        if (letterHeld) Let();
        typed = string.Concat(typed.ReplaceLineEndings(" ").Where(c => !char.IsControl(c)));
        if (closing || typed.Length == 0) return KeyEvent.None;
        int room = setup.Longest - text.Length;
        if (typed.Length > room)
        {
            typed = typed[..Fits(typed, room)];
            fullUntil = now + FullMs;
        }
        if (typed.Length > 0)
        {
            text = text.Insert(cursor, typed);
            cursor += typed.Length;
            result = -1;
        }
        Build();
        return typed.Length > 0 ? KeyEvent.Changed : KeyEvent.None;
    }

    // Never half a character.
    private static int Fits(string longer, int room)
    {
        int fits = 0;
        foreach (int at in StringInfo.ParseCombiningCharacters(longer)) if (at <= room) fits = at;
        return fits;
    }

    // The character behind the cursor, for the Delete key of a real keyboard.
    public KeyEvent Delete()
    {
        int before = cursor;
        MoveCursor(1);
        return cursor == before ? KeyEvent.None : Erase();
    }

    // What the player sees as one character, also when it has several parts.
    public KeyEvent Erase()
    {
        if (letterHeld) Let();
        if (closing || cursor == 0) return KeyEvent.None;
        int from = Before(cursor);
        text = text.Remove(from, cursor - from);
        cursor = from;
        result = -1;
        if (Begins && capitals == Capitals.Off) capitals = Capitals.Once;
        Build();
        return KeyEvent.Changed;
    }

    public void MoveCursor(int step)
    {
        if (letterHeld) Let();
        int next = step < 0 ? cursor == 0 ? 0 : Before(cursor)
            : cursor == text.Length ? cursor : cursor + StringInfo.GetNextTextElementLength(text, cursor);
        if (closing || next == cursor) return;
        cursor = next;
        Build();
    }

    private int Before(int at)
    {
        int from = 0;
        foreach (int start in StringInfo.ParseCombiningCharacters(text)) if (start < at) from = start;
        return from;
    }

    private KeyEvent Space(long now)
    {
        // Two spaces find nothing that one does not find.
        if (result >= 0 || setup.Search && (cursor == 0 || text[cursor - 1] == ' ')) return KeyEvent.None;
        return Type(" ", now);
    }

    private string Cased(string key) => capitals != Capitals.Off && key.Length == 1 && key != "ß" ? key.ToUpperInvariant() : key;

    private KeyEvent Accept(long now)
    {
        if (result >= 0) return KeyEvent.Result;
        var key = Rows[row][column];
        if (key == Paste) return Type(setup.Clipboard?.Invoke() ?? "", now);
        var changed = Type(Cased(key), now);
        // A letter is typed at once. Held, its variants open and take its place. In the search accents do not count.
        if (changed == KeyEvent.Changed && !setup.Search && Variants.ContainsKey(key[0])) (letterHeld, acceptSince) = (true, now);
        else After(key);
        return changed;
    }

    private void After(string key)
    {
        if (capitals != Capitals.Once || !char.IsLetter(key[0])) return;
        capitals = Capitals.Off;
        Build();
    }

    private void Open()
    {
        choices = [.. Variants[Rows[row][column][0]].Select(c => Cased(c.ToString()))];
        choice = 0;
        Build();
    }

    private KeyEvent Choose(int step)
    {
        int next = Math.Clamp(choice + step, 0, choices.Length - 1);
        if (next == choice) return KeyEvent.None;
        choice = next;
        text = text.Remove(cursor - 1, 1).Insert(cursor - 1, choices[next]);
        Build();
        return KeyEvent.Changed;
    }

    private void Let()
    {
        letterHeld = false;
        choices = [];
        After("a");
        Build();
    }

    private void Shift(long now)
    {
        // Twice quickly stays, the third press switches it off.
        capitals = capitals switch
        {
            Capitals.Locked => Capitals.Off,
            Capitals.Once => now - capitalsAt < TwiceMs ? Capitals.Locked : Capitals.Off,
            _ => Capitals.Once
        };
        capitalsAt = now;
        Build();
    }

    private void Layer()
    {
        signs = !signs;
        result = -1;
        var rows = Rows;
        row = Math.Min(row, rows.Length - 1);
        column = Math.Min(column, rows[row].Length - 1);
        Build();
    }

    // Selection

    private void Move(int x, int y)
    {
        var rows = Rows;
        if (result >= 0)
        {
            // Left leads back to the key it came from.
            if (x < 0) result = -1;
            else result = Math.Clamp(result + y, 0, results.Count - 1);
        }
        else if (x > 0 && column == rows[row].Length - 1 && results.Count > 0) result = 0;
        else
        {
            row = (row + y + rows.Length) % rows.Length;
            column = Math.Min(column, rows[row].Length - 1);
            column = (column + x + rows[row].Length) % rows[row].Length;
        }
        Build();
    }

    private KeyEvent GoBack()
    {
        if (choices.Length > 0)
        {
            // The plain letter stays.
            text = text.Remove(cursor - 1, 1).Insert(cursor - 1, choices[0]);
            Let();
            waiting = true;
            return KeyEvent.Changed;
        }
        if (result >= 0)
        {
            result = -1;
            Build();
            return KeyEvent.None;
        }
        if (setup.Search || !Changed) return KeyEvent.Close;
        (closing, yes, waiting) = (true, false, true);
        Build();
        return KeyEvent.None;
    }

    // "Keep the old title?" Nothing typed is lost with one press.
    private KeyEvent Answer(Buttons b, Buttons before)
    {
        (int x, int y) = Direction(b);
        if ((x != 0 || y != 0) && Direction(before) == (0, 0))
        {
            yes = x + y > 0;
            Build();
        }
        else if (b.Accept && !before.Accept && yes) return KeyEvent.Close;
        else if (b.Accept && !before.Accept || b.Back && !before.Back) return Stay();
        return KeyEvent.None;
    }

    private void Build()
    {
        var rows = Rows;
        View = new(setup.Title, setup.Back, setup.Hidden ? new('•', text.Length) : text, cursor, [.. rows.Select(r => r.Select(Cased).ToArray())], row, column, result, capitals, signs, choices, choice,
            closing ? setup.Question : null, yes, fullUntil != 0,
            closing ? [(HintKey.Accept, "Select"), (HintKey.Back, "Back")]
            : choices.Length > 0 ? [(HintKey.Change, "Choose"), (HintKey.Back, "Plain letter")]
            : result >= 0 ? [(HintKey.Accept, "Open"), (HintKey.Back, "Back to the keys")]
            : [(HintKey.Accept, "Type"), (HintKey.Reset, "Delete"), (HintKey.Details, "Space"), .. setup.Search ? Array.Empty<(HintKey, string)>() : [(HintKey.Section, "Cursor"), (HintKey.Capitals, "Capitals")],
                (HintKey.Signs, signs ? "ABC" : "Signs"), .. setup.Search ? Array.Empty<(HintKey, string)>() : [(HintKey.Menu, setup.Done)], (HintKey.Back, setup.Search ? "Close" : "Cancel")]);
    }
}
