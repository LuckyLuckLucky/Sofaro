using Godot;

namespace Sofaro.Shell;

// One page of a manual on black. The hints come from home, which lies above.
internal sealed class ManualScreen
{
    private readonly Control root = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true };
    private readonly TextureRect sheet = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore, TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps };
    private readonly Control canvas = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private string text = "", problem = "";
    private float seen = -1; // How far down the page is shown right now. It glides after the player.

    internal ManualScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        parent.AddChild(root);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(sheet);
        root.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.Draw += () => root.DrawRect(new(Vector2.Zero, root.Size), Look.Black);
        root.Resized += () => { root.QueueRedraw(); canvas.QueueRedraw(); };
        canvas.Draw += Draw;
    }

    // How wide a page is close up, in points of the window, and the tallest that a picture may be.
    internal Vector2I Room
    {
        get
        {
            float scale = root.GetViewportTransform().Scale.X;
            int wide = Math.Clamp((int)(root.Size.X * Look.ManualClose * scale), 1, 4096);
            return new(wide, Math.Min(wide * 3, 8192));
        }
    }

    // The height of the page close up, in heights of the screen.
    internal float Tall => sheet.Texture is { } page && root.Size.Y > 0 ? High(page) / (root.Size.Y - Look.ManualFoot) : 1;
    private float High(Texture2D page) => root.Size.X * Look.ManualClose * page.GetHeight() / Math.Max(1, page.GetWidth());

    internal void Open() => (root.Visible, seen) = (true, -1);

    internal void Close()
    {
        root.Visible = false;
        sheet.Texture = null;
        (text, problem) = ("", "");
    }

    // Page: null while it is still being drawn, then the one before stays.
    internal void Show(Texture2D? page, bool close, float down, string line, string trouble, bool still, float delta)
    {
        if (page != null && page != sheet.Texture)
        {
            sheet.Texture = page;
            seen = -1;
        }
        if ((line, trouble) != (text, problem))
        {
            (text, problem) = (line, trouble);
            canvas.QueueRedraw();
        }
        if (sheet.Texture is not { } now) return;
        var size = root.Size;
        float room = size.Y - Look.ManualFoot;
        if (close)
        {
            seen = seen < 0 || still || Math.Abs(seen - down) < .001f ? down : Mathf.Lerp(down, seen, MathF.Exp(-Look.ManualGlide * delta));
            float wide = size.X * Look.ManualClose, high = High(now);
            sheet.Size = new(wide, high);
            sheet.Position = new((size.X - wide) / 2, high <= room ? (room - high) / 2 : -seen * (high - room));
            return;
        }
        seen = -1;
        float scale = Math.Min(size.X / now.GetWidth(), (room - Look.ManualTop) / now.GetHeight());
        sheet.Size = new(now.GetWidth() * scale, now.GetHeight() * scale);
        sheet.Position = new((size.X - sheet.Size.X) / 2, Look.ManualTop + (room - Look.ManualTop - sheet.Size.Y) / 2);
    }

    private void Draw()
    {
        // Under the hints and the number of the page.
        canvas.DrawRect(new(0, canvas.Size.Y - Look.ManualFoot, canvas.Size.X, Look.ManualFoot), Look.Black);
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        if (problem != "") paint.Line(fonts.Regular, problem, body, (canvas.Size.X - Paint.Width(fonts.Regular, problem, body)) / 2, canvas.Size.Y / 2, Look.Text);
        // At the right, because the hints stand at the left.
        paint.Line(fonts.Regular, text, small, canvas.Size.X - Look.Margin - Paint.Width(fonts.Regular, text, small), canvas.Size.Y - Look.HintBottom, Look.Dim);
    }
}
