using System.Diagnostics;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

/// <summary>A calm picture while a game starts: its case on the right, its title on the left. It is a part of Sofaro's own window, so it
/// can never take the front away from the game, and it is whole in its first picture: often there is no second one.</summary>
internal sealed class StartScreen
{
    internal readonly record struct View(string Title, string? Console, string Line, bool Asks, bool Stop, bool Still);

    private static readonly (HintKey, string)[] None = [], Waiting = [(HintKey.Back, "Stop waiting")], Asking = [(HintKey.Accept, "Choose")];
    private readonly Control canvas = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private View? shown;
    private long begun;

    internal StartScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    internal static (HintKey, string)[] Hints(bool asks, bool mayLetGo) => asks ? Asking : mayLetGo ? Waiting : None;

    // Null: no game starts. Called in every frame.
    internal void Show(View? view)
    {
        if (view != null && shown == null) begun = Stopwatch.GetTimestamp();
        bool moves = view is { Still: false, Asks: false };
        if (shown == view && !moves) return;
        shown = view;
        canvas.Visible = view != null;
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        if (shown is not { } now) return;
        int size = Look.TitleSize(Look.DetailsTitle), body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float line = Look.DetailsLine(Look.TextFactor);
        var (title, scale) = Look.FitTitle(now.Title.ReplaceLineEndings(" "), Look.DetailsWidth, text => Paint.Width(fonts.Heading, text, size));
        float under = title.Length * size * scale + Look.DetailsLineGap;
        float top = (canvas.Size.Y - under - line - Look.StartGap) / 2 - Look.StartLift;
        if (now.Console is { Length: > 0 } console) paint.Line(fonts.Regular, Look.Shorten(Consoles.Shown(console), Look.DetailsWidth, text => Paint.Width(fonts.Regular, text, small)), small, Look.Margin, top - line, Look.Muted);
        canvas.DrawSetTransform(new(Look.Margin + Look.DetailsIndent, top), 0, Vector2.One * scale);
        for (int i = 0; i < title.Length; i++) paint.Line(fonts.Heading, title[i], size, 0, (i + .5f) * size, Look.Text);
        canvas.DrawSetTransform(Vector2.Zero);
        paint.Line(fonts.Regular, Look.Shorten(now.Line, Look.DetailsWidth, text => Paint.Width(fonts.Regular, text, body)), body, Look.Margin, top + under + line / 2, Look.Dim);
        float y = top + under + line + Look.StartGap;
        if (now.Asks)
        {
            float end = paint.Button("Keep waiting", Look.Margin, y, !now.Stop, ringed: true);
            paint.Button("Stop", end + Look.ChoiceGap + Look.RingGap + Look.RingWidth, y, now.Stop, ringed: true);
            return;
        }
        // Nobody knows how long a game takes, so the light only runs along the line and promises nothing.
        canvas.DrawRect(new(Look.Margin, y, Look.StartLine, Look.StartStroke), Look.Track);
        float at = now.Still ? 0 : (float)(Stopwatch.GetElapsedTime(begun).TotalSeconds / Look.StartSeconds % 1), wide = Look.StartLine * Look.StartPart;
        float from = now.Still ? 0 : at * (Look.StartLine + wide) - wide, to = Math.Min(from + wide, Look.StartLine);
        from = Math.Max(0, from);
        if (to > from) canvas.DrawRect(new(Look.Margin + from, y, to - from, Look.StartStroke), Look.White);
    }
}
