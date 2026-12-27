using Godot;
using Sofaro.Core;
using static Sofaro.Shell.Look;

namespace Sofaro.Shell;

// A single transform moves the physical case and its upside-down reflection together.
internal sealed class GameCase
{
    internal readonly Node3D Root = new();
    private readonly Face upright, mirror;
    private Vector3 start;
    private float angle, size;
    private Cover? bound;
    private int position;
    private string? caption, pending;
    private CaseShape shape = CaseShapes.Standard;
    private CaseModel? model;
    // The title on the case as it is drawn now. Null while the new one is not laid out yet.
    internal string? Drawn => pending == null ? caption : null;

    internal GameCase(Node parent, Fonts fonts)
    {
        parent.AddChild(Root);
        upright = new(Root, fonts, 1);
        mirror = new(Root, fonts, -1);
    }

    internal void Bind(string title, Cover cover, CaseShape form, int slot, bool shelf = false, CaseModel? body = null)
    {
        if (ReferenceEquals(bound, cover) && caption == title && position == slot && shape == form && ReferenceEquals(model, body)) return;
        Root.Visible = true;
        bool other = shape != form;
        if (other)
        {
            shape = form;
            upright.Form(form);
            mirror.Form(form);
        }
        if (other || !ReferenceEquals(model, body))
        {
            model = body;
            upright.Wear(form, body);
            mirror.Wear(form, body);
        }
        if (other || caption != title || bound?.Placeholder != cover.Placeholder)
        {
            // Never leave an old game's text on the new cover while layout is pending.
            upright.ClearText();
            mirror.ClearText();
            pending = caption = title;
        }
        bound = cover;
        position = slot;
        float power = shelf ? ShelfPose(slot).Power : Brightness(slot);
        upright.Print(cover, power);
        mirror.Print(cover, power * Energy.Reflection);
    }

    internal void Place(float distance)
    {
        var pose = ShelfPose(distance);
        Root.Position = pose.Position;
        Root.RotationDegrees = Vector3.Up * pose.Turn;
        Root.Scale = Vector3.One * pose.Scale;
        float edge = ShelfEdgePower * Mathf.Clamp(-distance, 0, 1);
        upright.Light(pose.Power, edge);
        mirror.Light(pose.Power * Energy.Reflection, edge * Energy.Reflection);
    }

    // A letter nobody sees. The first text in the room makes the graphics card load a program of its own, for about 40 ms. In the
    // first picture that is part of the start. In the second one, where the titles come, it swallowed short presses.
    internal static Label3D Smallest(Fonts fonts) => new()
    {
        Text = "A", Font = fonts.Strong, FontSize = SpineSize, OutlineSize = 0, PixelSize = .00002f, Position = Selected + Vector3.Up * .3f + Vector3.Back * .5f
    };

    internal bool LayoutText()
    {
        if (pending == null) return false;
        upright.WriteText(pending, bound!.Placeholder);
        mirror.CopyText(upright);
        pending = null;
        return true;
    }

    internal void Hide()
    {
        if (!Root.Visible) return;
        bound = null;
        caption = pending = null;
        Root.Visible = false;
        upright.Clear();
        mirror.Clear();
    }

    internal void Begin(int? from)
    {
        Root.Scale = Vector3.One;
        if (from < 0)
        {
            Root.Position = EnterPosition;
            Root.RotationDegrees = Vector3.Up * EnterTurn;
        }
        else if (from is int slot) Move(slot, 1);
        start = Root.Position;
        angle = Root.RotationDegrees.Y;
    }

    internal void Move(int slot, float progress)
    {
        Root.Position = start.Lerp(Position(slot), progress);
        Root.RotationDegrees = Vector3.Up * Mathf.Lerp(angle, Turn(slot), progress);
    }

    // Without a movement, or as the start of one from wherever the case is right now.
    internal void Put(Vector3 position, float turn)
    {
        Root.Position = position;
        Root.RotationDegrees = Vector3.Up * turn;
        Root.Scale = Vector3.One;
    }

    internal void Hold()
    {
        start = Root.Position;
        angle = Root.RotationDegrees.Y;
        size = Root.Scale.X;
        upright.Light(DetailsPower);
        mirror.Light(DetailsPower * Energy.Reflection);
    }

    internal void Glide(Vector3 position, float turn, float progress)
    {
        Put(start.Lerp(position, progress), Mathf.Lerp(angle, turn, progress));
        Root.Scale = Vector3.One * Mathf.Lerp(size, 1, progress);
    }

    internal Vector3 Corner(int x, int y) => Root.ToGlobal(new(
        x * (shape.Width / 2 + FrameGap) + CaseShift(shape.Width), y == 0 ? -FrameGap : shape.Height + FrameGap, shape.Depth / 2));

    private sealed class Face
    {
        private readonly StandardMaterial3D front = Surface(FrontRoughness), spine = Surface(SpineRoughness);
        private readonly Label3D title, side;
        private readonly StandardMaterial3D shell = Material(White, ShellRoughness);
        private readonly Node3D body;
        private readonly MeshInstance3D hull, cover, back;
        private readonly QuadMesh coverMesh = new(), backMesh = new();
        private CaseShape shape = null!;

        internal Face(Node parent, Fonts fonts, float sign)
        {
            var root = new Node3D { Scale = new(1, sign, 1) };
            parent.AddChild(root);
            body = new Node3D();
            root.AddChild(body);
            shell.Emission = White;
            shell.EmissionEnergyMultiplier = 0;
            shell.Clearcoat = ShellCoat;
            hull = new() { MaterialOverride = shell };
            cover = new() { Mesh = coverMesh, MaterialOverride = front };
            back = new() { Mesh = backMesh, MaterialOverride = spine, RotationDegrees = Vector3.Down * 90 };
            foreach (var part in new[] { hull, cover, back }) body.AddChild(part);
            title = new Label3D
            {
                Font = fonts.Heading,
                FontSize = ArtSize,
                OutlineSize = 0,
                Modulate = White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            side = new Label3D { Font = fonts.Strong, RotationDegrees = new(0, -90, -90) };
            // The floor is transparent like text. Drawn after it, a mirrored title would lie bright on top of the floor
            // and over the hints. Drawn before it, the floor dims it like the cover.
            if (sign < 0)
                foreach (var label in new[] { title, side })
                {
                    (label.RenderPriority, label.OutlineRenderPriority) = (-1, -2);
                    label.Modulate = MirrorText;
                    label.OutlineModulate = MirrorOutline;
                }
            body.AddChild(title);
            body.AddChild(side);
            Form(CaseShapes.Standard);
            Wear(CaseShapes.Standard, null);
        }

        // Another kind of case. The middle of its foot stands where the case stands.
        internal void Form(CaseShape next)
        {
            shape = next;
            body.Position = new(CaseShift(next.Width), next.Height / 2, 0);
            var label = next.Label;
            coverMesh.Size = new(label.Width, label.Height);
            cover.Position = new(label.X, label.Y, CaseMesh.Front(next) + Offset);
            title.Position = cover.Position + new Vector3(ArtInset - label.Width / 2, label.Height / 2 - ArtInset, Offset);
            back.Visible = next.Spine;
            backMesh.Size = new(next.Depth - Border, next.Height - Border);
            back.Position = Vector3.Left * (next.Width / 2 + Offset);
            side.Position = back.Position + Vector3.Left * Offset;
        }

        // Our own model of this shape, or the one that is drawn from its measures.
        internal void Wear(CaseShape form, CaseModel? model)
        {
            hull.Mesh = model?.Mesh ?? CaseMesh.Of(form);
            shell.AlbedoTexture = model?.Sheet;
            shell.AlbedoColor = model != null && form.Coloured ? Tint(form.Plastic) : White;
        }

        private static StandardMaterial3D Surface(float roughness)
        {
            var material = Material(White, roughness);
            material.Clearcoat = Coat;
            material.ClearcoatRoughness = CoatRoughness;
            return material;
        }

        internal void Clear() => front.AlbedoTexture = front.EmissionTexture = null;

        internal void Print(Cover cover, float power)
        {
            front.AlbedoTexture = front.EmissionTexture = cover.Texture;
            var (u, v, x, y) = FrontCrop(cover.Texture.GetWidth(), cover.Texture.GetHeight(), shape.Label.Width, shape.Label.Height);
            front.Uv1Scale = new(u, v, 1);
            front.Uv1Offset = new(x, y, 0);
            Light(power);
            spine.AlbedoColor = spine.Emission = Tint(cover.Palette.Far);
        }

        internal void Light(float power, float edge = 0)
        {
            shell.EmissionEnergyMultiplier = edge;
            front.EmissionEnergyMultiplier = power;
            spine.EmissionEnergyMultiplier = power * SpineEnergy;
        }

        internal void ClearText() => title.Visible = side.Visible = false;

        internal void CopyText(Face source)
        {
            title.Visible = source.title.Visible;
            if (title.Visible)
            {
                title.Text = source.title.Text;
                title.LineSpacing = source.title.LineSpacing;
                title.Width = source.title.Width;
                title.PixelSize = source.title.PixelSize;
            }
            side.Visible = shape.Spine;
            side.Text = source.side.Text;
            side.FontSize = source.side.FontSize;
            side.PixelSize = source.side.PixelSize;
        }

        internal void WriteText(string text, bool placeholder)
        {
            title.Visible = placeholder;
            if (placeholder) WriteHeading(text);
            side.Visible = shape.Spine;
            if (shape.Spine) Write(side, text, SpineSize, SpinePixels, shape.Height - 2 * Border);
        }

        private void WriteHeading(string text)
        {
            title.Text = text.ReplaceLineEndings(" ");
            using var paragraph = new TextParagraph
            {
                BreakFlags = TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive |
                    TextServer.LineBreakFlag.TrimStartEdgeSpaces | TextServer.LineBreakFlag.TrimEndEdgeSpaces
            };
            paragraph.AddString(title.Text, title.Font, title.FontSize);
            // Keep the glyph resolution constant and fit more text by reducing its physical scale.
            float available = shape.Label.Width - 2 * ArtInset;
            int longest = WordWidth(title.Text, word => title.Font.GetStringSize(word, fontSize: title.FontSize).X);
            int width = Math.Max(longest + 1, (int)Math.Ceiling(available / TitlePixels));
            float height = title.Font.GetHeight(title.FontSize);
            float advance = title.FontSize * ArtLeading;
            title.LineSpacing = advance - height;
            paragraph.Width = width;
            while (paragraph.GetLineCount() > ArtLines ||
                (height + (paragraph.GetLineCount() - 1) * advance) * available / width > shape.Label.Height / 2 - ArtInset)
            {
                width += width / 10;
                paragraph.Width = width;
            }
            title.Width = width;
            title.PixelSize = available / width;
        }

        private static void Write(Label3D label, string text, int size, float pixelSize, float width)
        {
            label.Text = text.ReplaceLineEndings(" ");
            label.FontSize = size;
            label.PixelSize = Math.Min(pixelSize, width / label.Font.GetStringSize(label.Text, fontSize: label.FontSize).X);
        }
    }
}
