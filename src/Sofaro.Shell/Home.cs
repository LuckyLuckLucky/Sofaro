using System.Diagnostics;
using System.Globalization;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

internal sealed class Home
{
    private readonly Control canvas = new();
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private readonly HintPaint symbols;
    private (string Title, int Index, int Count) selection;
    private (LaunchState State, string Message, Hint Hint, PadPlan Swap, bool Stop, DateTime Minute) status;
    private string[] lines = [];
    private float titleScale, titleFactor;
    private bool shelf, details, played;
    private (HintKey Key, string Label)[]? other;
    private (GamePlace? Place, string Query, bool Letters, string Offer) at = (null, "", true, "");
    private (HintKey Key, long Until) turned; // The neighbours of this line are seen for a moment.
    private bool Searching => at.Query != ""; // B ends the search first.

    // The player went to another console or list with a button.
    internal void Turned(HintKey key)
    {
        turned = (key, Stopwatch.GetTimestamp() + (long)(Look.TurnSeconds * Stopwatch.Frequency));
        canvas.QueueRedraw();
    }

    // The console and the list above the row. Letters: the games stand by their titles.
    internal void Where(GamePlace place, string query, bool letters, string offer)
    {
        var next = (place, query, letters, offer);
        // The place is the same object until something in it changes.
        if (ReferenceEquals(at.Place, place) && at == next) return;
        at = next;
        canvas.QueueRedraw();
    }

    internal Home(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        symbols = new(canvas, fonts, paint);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    internal void Select(string title, int index, int count, Pose pose = Pose.Row)
    {
        bool moved = shelf != (pose == Pose.Shelf);
        shelf = pose == Pose.Shelf;
        details = pose == Pose.Details;
        if (moved || selection.Title != title || titleFactor != Look.TextFactor)
        {
            int pixels = Look.TitleSize(Look.Title);
            string plain = title.ReplaceLineEndings(" ");
            (lines, titleScale) = shelf ? ([plain], 1) : Look.FitTitle(plain, Look.TitleWidth, text => Paint.Width(fonts.Heading, text, pixels));
        }
        titleFactor = Look.TextFactor;
        selection = (title, index, count);
        canvas.QueueRedraw();
    }

    // The button "Details" is the selected one.
    internal bool Beside
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            canvas.QueueRedraw();
        }
    }

    // Where the button Back leads from home, in a word.
    internal string Back { private get; set; } = "Menu";

    // Nothing could be opened. Only the message and the way out are drawn.
    internal bool Stuck { private get; set; }

    // The menu and the settings draw themselves. Only the clock and their hints come from here. Null shows home again.
    internal void Cover((HintKey Key, string Label)[]? hints)
    {
        if (ReferenceEquals(other, hints)) return;
        other = hints;
        canvas.QueueRedraw();
    }

    internal void Update(LaunchState state, string message, Hint hint, PadPlan swap, bool stop, bool hasPlayed = false)
    {
        if (turned.Until != 0 && Stopwatch.GetTimestamp() >= turned.Until)
        {
            turned = default;
            canvas.QueueRedraw();
        }
        var now = DateTime.Now;
        var next = (state, message, hint, swap, stop, new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0));
        if (next == status && played == hasPlayed) return;
        played = hasPlayed;
        status = next;
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        // The first canvas draw can precede Main's first process tick.
        if (status.Message == null) return;
        float right = canvas.Size.X - Look.Margin;
        Clock(right);
        if (details || other != null)
        {
            // Everything else on that screen is drawn by the screen itself.
            HintBar(right);
            return;
        }
        Tabs(right);
        if (at.Offer != "")
        {
            int pixels = Look.TextSize(Look.Hints);
            float scale = Look.FitScale(Paint.Width(fonts.Regular, at.Offer, pixels), Look.TitleWidth);
            canvas.DrawSetTransform(new(Look.Margin, Look.OfferY(Look.TextFactor)), 0, Vector2.One * scale);
            paint.Line(fonts.Regular, at.Offer, pixels, 0, 0, Look.Dim);
            canvas.DrawSetTransform(Vector2.Zero);
        }
        float y = TitleBlock();
        if (selection.Count == 0)
        {
            if (status.State == LaunchState.Browsing || Stuck) HintBar(right);
            return;
        }
        if (status.State == LaunchState.StartSlow)
        {
            float end = paint.Button("Keep waiting", Look.Margin, y, !status.Stop);
            paint.Button("Stop", end + Look.ChoiceGap, y, status.Stop);
        }
        else if (status.State == LaunchState.Browsing)
        {
            bool beside = Beside && !shelf;
            float end = paint.Button(played ? "Continue" : "Play", Look.Margin, y, !beside, true);
            if (!shelf) paint.Button(Say.It("Details"), end + Look.ChoiceGap, y, beside);
        }
        // Seen only when the player switched to Sofaro. Nothing is drawn behind a game.
        else if (InGame) paint.Button("Resume", Look.Margin, y, true, true);
        HintBar(right);
    }

    // One quiet line: the console and the list of now, each behind the button that changes it. Right after such a button its
    // neighbours stand there instead, so nobody goes through them blind.
    private void Tabs(float right)
    {
        if (at.Place is not { } place || place.Consoles[0].Count == 0) return;
        float end = right - Paint.Width(fonts.Strong, DayTime.Widest, Look.TextSize(Look.Clock)) - Look.PadGap - Look.PadWidth - Look.TabGap;
        bool browsing = status.State == LaunchState.Browsing;
        int large = Look.TextSize(Look.Body), small = Look.TextSize(Look.Hints);
        float x = Look.Margin;
        if (browsing && turned.Until != 0 && !Searching)
        {
            var (names, chosen) = turned.Key == HintKey.Section ? (place.Consoles, place.Console) : (place.Lists, place.List);
            x = symbols.Symbol(turned.Key, x, Look.ClockY, status.Hint, status.Swap) + Look.KeyGap;
            var count = names[chosen].Count.ToString("N0", CultureInfo.InvariantCulture);
            float number = Look.KeyGap + Paint.Width(fonts.Regular, count, small);
            foreach (var tab in Look.PlaceTabs([.. names.Select(one => one.Name)], chosen, number, end - x, text => Paint.Width(fonts.Strong, text, large), text => Paint.Width(fonts.Regular, text, small)))
            {
                if (tab.Index != chosen) paint.Line(fonts.Regular, tab.Name, small, x + tab.X, Look.ClockY, Look.Muted);
                else paint.Line(fonts.Regular, count, small, paint.Line(fonts.Strong, tab.Name, large, x + tab.X, Look.ClockY, Look.White) + Look.KeyGap, Look.ClockY, Look.Dim);
            }
            return;
        }
        // A search stands in the place of the list: going to one of them ends it.
        // How many games it has stands at the bottom right.
        string name = Searching ? $"{place.Among}: {at.Query}" : place.Lists[place.List].Name;
        float Button(HintKey key) => browsing ? symbols.SymbolWidth(key, status.Hint, status.Swap) + Look.KeyGap : 0;
        float room = end - x - Button(HintKey.Section) - Button(HintKey.List) - Look.TabGap;
        var (console, list) = Look.PlaceNow(place.Consoles[place.Console].Name, name, room, text => Paint.Width(fonts.Strong, text, large));
        Key(HintKey.Section);
        x = paint.Line(fonts.Strong, console, large, x, Look.ClockY, Look.White) + Look.TabGap;
        Key(HintKey.List);
        paint.Line(fonts.Strong, list, large, x, Look.ClockY, Look.White);

        void Key(HintKey key)
        {
            if (browsing) x = symbols.Symbol(key, x, Look.ClockY, status.Hint, status.Swap) + Look.KeyGap;
        }
    }

    private bool InGame => status.State is LaunchState.Running or LaunchState.Recovered;

    private float TitleBlock()
    {
        float top = Look.TitleTop + (canvas.Size.Y - Look.BaseHeight) / 2;
        int size = Look.TitleSize(Look.Title);
        float step = size * Look.Leading;
        if (shelf)
        {
            float width = canvas.Size.X - 2 * Look.Margin;
            float scale = Look.ShelfTitleScale(Paint.Width(fonts.Heading, lines[0], size), step, width, Look.TextFactor);
            float middle = Look.ShelfTitleAt(step * scale, Look.TextFactor) + (canvas.Size.Y - Look.BaseHeight) / 2;
            canvas.DrawSetTransform(new(Look.Margin + Look.TitleIndent * scale, middle), 0, Vector2.One * scale);
            paint.Line(fonts.Heading, lines[0], size, 0, 0, Look.Text);
            top = middle + step * scale / 2; // The button belongs to the title.
        }
        else
        {
            canvas.DrawSetTransform(new(Look.Margin + Look.TitleIndent, top), 0, Vector2.One * titleScale);
            float offset = step / 2;
            foreach (string line in lines)
            {
                paint.Line(fonts.Heading, line, size, 0, offset, Look.Text);
                offset += step;
            }
        }
        if (!shelf) top += step * lines.Length * titleScale;
        canvas.DrawSetTransform(Vector2.Zero);
        if (shelf && status.Message == "") return top + Look.PlayGap;
        int body = Look.TextSize(Look.Body);
        string message = status.Message.ReplaceLineEndings(" ");
        // Never smaller than the hints, or nobody can read it from the sofa. What is longer gets a second line.
        int least = Look.TextSize(Look.Hints);
        while (body > least && Paint.Width(fonts.Regular, message, body) > Look.TitleWidth) body--;
        float Measure(string text) => Paint.Width(fonts.Regular, text, body);
        string[] parts = Measure(message) <= Look.TitleWidth ? [message] : [.. Look.Lines(message, Look.TitleWidth, Measure)];
        if (parts.Length > 2) parts = [parts[0], Look.Shorten(string.Join(" ", parts[1..]), Look.TitleWidth, Measure)];
        float height = body * Look.BodyLeading;
        top += Look.MessageGap;
        foreach (string part in parts)
        {
            paint.Line(fonts.Regular, part, body, Look.Margin, top + height / 2, Look.Dim);
            top += height;
        }
        return top + Look.PlayGap;
    }

    private void Clock(float right)
    {
        var time = DayTime.Text(status.Minute);
        int pixels = Look.TextSize(Look.Clock);
        float left = right - Paint.Width(fonts.Strong, time, pixels);
        paint.Line(fonts.Strong, time, pixels, left, Look.ClockY, Look.Text);
        if (status.Hint != Hint.Keyboard) Controller(new(left - Look.PadGap - Look.PadWidth / 2f, Look.ClockY));
    }

    // Half of the outline, from the top middle to the bottom middle. The other half is mirrored.
    private static readonly Vector2[] pad = [new(7.5f, -10), new(10, -9.3f), new(12, -7.3f), new(13, -4.5f), new(15, 5),
        new(15.2f, 7.5f), new(14.2f, 9.5f), new(12.4f, 10.2f), new(10.4f, 9.4f), new(6.3f, 5.2f), new(5, 4.8f)];

    private void Controller(Vector2 centre)
    {
        paint.Ground(new(centre - new Vector2(16 + Look.GroundSide, 10 + Look.GroundSide), new Vector2(16 + Look.GroundSide, 10 + Look.GroundSide) * 2));
        var outline = pad.Concat(pad.Reverse().Select(p => new Vector2(-p.X, p.Y))).Append(pad[0]);
        canvas.DrawPolyline([.. outline.Select(p => centre + p)], Look.Text, Look.Outline, true);
        Vector2 cross = centre + new Vector2(-6.2f, -2.8f), arm = new(3, 0);
        canvas.DrawLine(cross - arm, cross + arm, Look.Text, Look.Outline, true);
        canvas.DrawLine(cross - arm.Orthogonal(), cross + arm.Orthogonal(), Look.Text, Look.Outline, true);
        canvas.DrawCircle(centre + new Vector2(6.2f, -2.8f), 1.5f, Look.Text, true, -1, true);
    }

    private void HintBar(float right)
    {
        float y = canvas.Size.Y - Look.HintBottom;
        int pixels = Look.TextSize(Look.Hints);
        float x = Look.Margin;
        var all = (other ?? HintList()).ToArray();
        // While a game runs nothing can be browsed.
        bool counts = !(details || other != null || InGame || Stuck);
        string position = $"{(selection.Count == 0 ? 0 : selection.Index + 1)} of {selection.Count}";
        float room = right - x - (counts ? Paint.Width(fonts.Regular, position, pixels) + Look.HintGap : 0);
        var (hints, gap) = Look.PlaceHints([.. all.Select(hint => (hint.Key, symbols.Width(hint.Key, hint.Label, status.Hint, status.Swap)))], room);
        foreach (int i in hints) x = symbols.Draw(all[i].Key, all[i].Label, x, y, status.Hint, status.Swap) + gap;
        if (!counts) return;
        paint.Line(fonts.Regular, position, pixels, right - Paint.Width(fonts.Regular, position, pixels), y, Look.White);
        if (shelf && selection.Count > 0)
        {
            Vector2 start = new(right - Look.ProgressWidth, y + Look.ProgressOffset);
            Vector2 width = Vector2.Right * Look.ProgressWidth;
            paint.Ground(new(start - Vector2.One * Look.GroundSide, width + Vector2.One * 2 * Look.GroundSide));
            canvas.DrawLine(start, start + width, Look.Track, Look.ProgressStroke);
            canvas.DrawLine(start, start + width * ((selection.Index + 1f) / selection.Count),
                Look.White, Look.ProgressStroke);
        }
    }

    // What the buttons do here. Which symbols they get is decided in one place, HintPaint.
    private IEnumerable<(HintKey Key, string Label)> HintList()
    {
        if (Stuck)
        {
            yield return (HintKey.Back, "Close Sofaro");
            yield break;
        }
        string action = status.State switch
        {
            LaunchState.StartSlow => "Choose",
            LaunchState.Browsing => Beside && !shelf && !details ? "Details" : details && played ? "Continue" : "Play",
            LaunchState.Running or LaunchState.Recovered => "Resume",
            LaunchState.StartFailed or LaunchState.AlreadyRunning => "Dismiss",
            _ => ""
        };
        if (action == "") yield break;
        if (selection.Count > 0) yield return (HintKey.Accept, action);
        bool browsing = status.State == LaunchState.Browsing;
        if (browsing && !details)
        {
            if (selection.Count > 0 && (!Beside || shelf)) yield return (HintKey.Details, "Details");
            yield return (HintKey.Search, "Search");
            // The keyboard has no key for it.
            if (selection.Count > 0 && status.Hint != Hint.Keyboard) yield return (HintKey.Letter, at.Letters ? "Letter" : "10 games");
            if (selection.Count > 0 && !shelf && !Searching) yield return (HintKey.Shelf, "Shelf");
            if (selection.Count > 0 && !Searching) yield return (HintKey.Art, "Large picture");
        }
        if (status.State != LaunchState.StartSlow) yield return (HintKey.Back, InGame ? "Back to game" : browsing && !shelf && !details && !Searching ? Back : "Back");
        if (browsing && details) yield return (HintKey.Details, "Options");
        if (browsing && details && selection.Count > 1) yield return (HintKey.Section, "Previous / next game");
    }
}
