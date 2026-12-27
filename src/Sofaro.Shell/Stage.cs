using System.Diagnostics;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// What stands on the stage. Game: whose cover lights the room, and lies on the case when there is no model.
internal sealed record StageItem(ModelKind Kind, string Key, string Console, Game? Game)
{
    // Without a key no model is asked for: only the light of the game, or the game itself in its case.
    internal static StageItem Light(string console, Game? game) => new(ModelKind.World, "", console, game);
    internal static StageItem Case(string console, Game? game) => new(ModelKind.Console, "", console, game);
}

// One large object in the room of the cases, for the main menu and the choice of a console. It turns slowly and stands on its reflection.
internal sealed class Stage(SubViewport view, Room room, Covers covers, PlayerModels models, CaseModels bodies, Look.Fonts fonts, Action changed)
{
    private readonly Node3D upright = new(), mirror = new() { Scale = new(1, -1, 1) };
    private readonly Dictionary<(ModelKind, string), OwnShape?> shapes = [];
    private GameCase? box;
    private StandardMaterial3D? body, dull, glass;
    private StageItem? item;
    private Node3D? shown; // The model on the stage. Its reflection is a copy with the same meshes.
    private long began, last;
    private float from, turned;
    private bool built, still, begun, aside; // Aside: rows stand to the left of it.
    private bool dark; // The display waits for its picture.
    private Vector2? screen; // How large the screen is that shows the game. Null: there is none.
    private bool bare; // Waits for the body of the case. Without it the label would lie inside of a plain one.
    private OwnShape? own; // Our own object on the stage. Null: a model, or a game in its case.

    internal bool Open { get; private set; }

    // Null in runs that show no games on displays.
    internal DisplayScenes? Scenes { get; set; }

    // Null: the room is empty.
    internal void Show(StageItem? next, int direction, bool reduced, bool beside = false)
    {
        if (!Open)
        {
            Open = true;
            if (upright.GetParent() == null)
            {
                view.AddChild(upright);
                view.AddChild(mirror);
            }
            upright.Visible = mirror.Visible = true;
        }
        still = reduced;
        if (item == next && begun && aside == beside) return;
        bool other = !begun || aside != beside || item?.Kind != next?.Kind || item?.Key != next?.Key;
        (item, begun, aside) = (next, true, beside);
        HashSet<string> game = next?.Game == null ? [] : [next.Game.Id];
        covers.Keep(game, game);
        Light();
        if (!other)
        {
            // Only the game is another one now, for example after an import.
            Glass();
            if (built && next is { Kind: ModelKind.Console } && shown == null && own == null) Case(next);
            return;
        }
        (began, from, turned, last) = (Stopwatch.GetTimestamp(), reduced ? 0 : direction * Look.StageSlide, 0, 0);
        Build();
        Tick();
    }

    internal void Close()
    {
        if (!Open) return;
        (Open, begun, item) = (false, false, null);
        Clear();
        upright.Visible = mirror.Visible = false;
    }

    private void Light()
    {
        room.Light(item?.Game != null ? covers.Load(item.Game.Id).Palette : CoverPalette.Placeholder(item?.Console ?? "Sofaro"));
        changed();
    }

    private void Clear()
    {
        foreach (var child in mirror.GetChildren()) child.QueueFree();
        foreach (var child in upright.GetChildren())
            if (child == shown) upright.RemoveChild(child); // It belongs to PlayerModels and comes again.
            else child.QueueFree();
        (shown, own, screen, bare) = (null, null, null, false);
        box?.Hide();
    }

    private void Build()
    {
        Clear();
        room.Covers(false);
        if (item is not { } now)
        {
            built = true;
            changed();
            return;
        }
        if (now.Key == "")
        {
            built = true;
            if (now.Kind == ModelKind.Console) Case(now);
        }
        else if (models.Get(now.Kind, now.Key) is { } model)
        {
            shown = model.Root;
            if (model.Screen is { } display)
            {
                display.MaterialOverride = glass ??= Glassy();
                screen = ((QuadMesh)display.Mesh).Size;
            }
            upright.AddChild(shown);
            mirror.AddChild(shown.Duplicate());
            built = true;
            Glass();
        }
        // Until it is known whether there is a model nothing stands there, or the own shape would flash up each time.
        else if (built = models.Known(now.Kind, now.Key))
        {
            if (!shapes.TryGetValue((now.Kind, now.Key), out own))
                shapes[(now.Kind, now.Key)] = own = now.Kind == ModelKind.World ? StageShapes.World(now.Key) : ConsoleShapes.Of(now.Key);
            if (own != null) Own(own);
            else Case(now);
        }
        changed();
    }

    private void Own(OwnShape shape)
    {
        // The flat top of a console would be one white spot under the lamp.
        var surface = item!.Kind == ModelKind.World ? body ??= Look.Material(Look.White, Look.ShellRoughness) : dull ??= Look.Material(Look.White, Look.ConsoleRoughness);
        foreach (var root in new[] { upright, mirror })
        {
            var part = new MeshInstance3D { Mesh = shape.Mesh, MaterialOverride = surface, Transform = shape.Stands };
            root.AddChild(part);
            if (shape.Screen is not { } display) continue;
            glass ??= Glassy();
            screen = display.Size;
            part.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = display.Size }, MaterialOverride = glass, Transform = display.Place });
        }
        Glass();
    }

    // Without a shine: the lamp would be a white spot on the picture as soon as the screen leans back.
    private static StandardMaterial3D Glassy()
    {
        var made = Look.Material(Look.Black, .6f);
        made.MetallicSpecular = .1f;
        return made;
    }

    // A screen shows the game that lights the room.
    private void Glass()
    {
        if (glass == null || item == null || screen is not { } size) return;
        bool runs = item.Game != null && OwnModels.Runs(item.Kind, item.Key);
        if (runs && Scenes?.Get(item.Game!.Id) is { } scene)
        {
            (glass.EmissionTexture, glass.Emission, glass.EmissionEnergyMultiplier) = (scene, Look.Black, .55f);
            // From the top: a game for the Nintendo DS has both displays in one picture.
            var (wide, high, left, top) = Look.FrontCrop(scene.GetWidth(), scene.GetHeight(), size.X, size.Y);
            (glass.Uv1Scale, glass.Uv1Offset) = (new(wide, high, 1), new(left, top, 0));
            dark = false;
            return;
        }
        // Switched off for a moment, or the cover would flash up first.
        dark = runs && Scenes?.Waits(item.Game!.Id) == true;
        var cover = item.Game == null || dark ? null : covers.Load(item.Game.Id);
        glass.EmissionTexture = cover?.Texture;
        glass.Emission = cover == null ? Look.Tint(CoverPalette.Placeholder(item.Console).Main) : Look.Black;
        glass.EmissionEnergyMultiplier = cover == null ? .25f : .55f;
        if (cover == null) return;
        var (u, v, x, y) = runs && !cover.Placeholder ? Look.DisplayCrop(cover.Texture.GetWidth(), cover.Texture.GetHeight(), size.X, size.Y, item.Key is "gb" or "gbc" or "gba")
            : Look.FrontCrop(cover.Texture.GetWidth(), cover.Texture.GetHeight(), size.X, size.Y);
        (glass.Uv1Scale, glass.Uv1Offset) = (new(u, v, 1), new(x, y, 0));
    }

    // A console without a model: one of its games stands there, as large as on the shelf.
    private void Case(StageItem now)
    {
        if (now.Game is not { } game) return;
        room.Covers(true);
        box ??= new(view, fonts);
        var shape = CaseShapes.Of(now.Console);
        var body = bodies.Get(shape);
        if (bare = !bodies.Known(shape))
        {
            box.Hide();
            return;
        }
        box.Bind(game.Title ?? game.Id, covers.Load(game.Id), shape, 0, body: body);
        box.LayoutText();
    }

    private float Progress(long now) => Math.Clamp((float)Stopwatch.GetElapsedTime(began, now).TotalSeconds / Look.StageSeconds, 0, 1);

    // Once per picture while the page is open. Seen: nothing lies over it, Sofaro is in front and somebody is there. Without that the object
    // stands still and nothing is drawn, but what is missing goes on being read.
    internal void Tick(bool seen = true)
    {
        if (!Open) return;
        bool news = models.Poll(model => model.Root == shown);
        if (news && !built) Build();
        if (Scenes?.Poll() == true || dark && item?.Game is { } waits && Scenes?.Waits(waits.Id) == false)
        {
            Glass();
            changed();
            news = true;
        }
        if (covers.Poll() is { } id && item?.Game?.Id == id)
        {
            Light();
            Glass();
            if (built && shown == null && own == null && item.Kind == ModelKind.Console) Case(item);
        }
        if (bare)
        {
            bodies.Poll();
            if (item is { } one && bodies.Known(CaseShapes.Of(one.Console)))
            {
                Case(one);
                changed();
                news = true;
            }
        }
        if (!seen && built && Progress(Stopwatch.GetTimestamp()) >= 1)
        {
            last = 0;
            return;
        }
        long now = Stopwatch.GetTimestamp();
        float seconds = last == 0 ? 0 : Math.Min(.1f, (float)Stopwatch.GetElapsedTime(last, now).TotalSeconds);
        last = now;
        // It waits for a model that is still being read, so nobody misses its way in.
        if (!built) (began, seconds) = (now, 0);
        float progress = Progress(now);
        if (still && progress >= 1 && !news) return;
        turned += seconds;
        float ease = 1 - MathF.Pow(1 - progress, 3);
        float turn = Look.StageTurn + (still ? 0 : Look.StageSwing * MathF.Sin(turned * Look.StageSpeed));
        var place = Look.StagePlace + Vector3.Right * (from * (1 - ease) + (aside ? Look.AsideShift : 0));
        float size = aside ? Look.AsideSize : 1;
        upright.Position = mirror.Position = place;
        upright.RotationDegrees = Vector3.Up * (turn + from * 40 * (1 - ease));
        mirror.RotationDegrees = upright.RotationDegrees;
        upright.Scale = Vector3.One * size;
        mirror.Scale = new Vector3(1, -1, 1) * size; // Godot reads the turn back out of the scale, so it is said again.
        if (!bare) box?.Put(place + Look.StageCase, turn);
        changed();
    }
}
