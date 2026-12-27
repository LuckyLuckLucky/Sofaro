using System.Diagnostics;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Details shows only the selected case. Stage is only for the room: one large object, further to the right than a case.
internal enum Pose { Row, Shelf, Details, Stage }

internal sealed class CaseRow : IDisposable
{
    private readonly SubViewport view = new()
    {
        OwnWorld3D = true,
        UseDebanding = true,
        RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
    };
    private readonly TextureRect picture = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
    private readonly Room room;
    private Label3D? first3D; // Only in the first picture.
    private readonly Covers covers;
    private readonly GameCase[] cases;
    private readonly PlayerModels models;
    private readonly CaseModels bodies = new();

    // One large object in the same room instead of the cases.
    internal Stage Stage { get; }

    internal void ShowStage(StageItem? item, int direction, bool reduced, bool beside = false)
    {
        if (!Stage.Open)
        {
            foreach (var one in cases) one.Hide();
            (visible, first, gliding, pose) = (0, -1, false, Pose.Row);
            slide.Begin(false);
            room.Begin(Pose.Stage);
            room.Move(1);
        }
        Resize();
        Stage.Show(item, direction, reduced, beside);
    }

    internal void CloseStage()
    {
        if (!Stage.Open) return;
        Stage.Close();
        room.Begin(Pose.Row);
        room.Move(1);
    }

    private readonly int[] indices = new int[Look.ShelfCases];
    private readonly bool trial;
    private Pose pose;
    private bool OnShelf => pose == Pose.Shelf;
    private bool playing, gliding, overShelf;
    private StartProbe? setup;
    private readonly bool originalAtlas;
    private int atlas;
    private float centre, origin;
    internal bool HomeBound => pose == Pose.Row && visible == Look.Cases;
    internal Vector2I Size => view.Size;
    internal Texture2D Picture => view.GetTexture();
    internal string? Caption => visible == 0 ? null : cases[ShelfWindow.Slot(first)].Drawn;
    internal long PlaceholderBytes => covers.PlaceholderBytes;
    internal long CoverBytes => covers.Bytes;
    private readonly Func<int, Game> game;
    private int first = -1, visible;
    private readonly Slide slide = new();
    private long selectionStart;

    internal CaseRow(Control parent, Look.Fonts fonts, Covers covers, PlayerModels models, Func<int, Game> game, bool trial, StartProbe? startup)
    {
        setup = startup;
        originalAtlas = startup != null && OS.GetEnvironment("SOFARO_START_ATLAS") == Look.GlShadowAtlas.ToString();
        this.covers = covers;
        this.game = game;
        this.trial = trial;
        parent.AddChild(view);
        room = new(view);
        setup?.Mark("shaders");
        cases = Enumerable.Range(0, Look.ShelfCases).Select(_ => new GameCase(view, fonts)).ToArray();
        Stage = new(view, room, covers, models, bodies, fonts, Refresh);
        this.models = models;
        first3D = GameCase.Smallest(fonts);
        view.AddChild(first3D);
        parent.AddChild(picture);
        picture.Texture = view.GetTexture();
        picture.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        picture.Draw += Frame;
        RenderingServer.PositionalSoftShadowFilterSetQuality(RenderingServer.ShadowQuality.SoftUltra);
    }

    private void Frame()
    {
        if (visible == 0 || pose == Pose.Details) return;
        Vector2 Point(int x, int y) => room.Camera.UnprojectPosition(cases[ShelfWindow.Slot(first)].Corner(x, y)) * picture.Size / view.Size;
        picture.DrawPolyline([Point(-1, 1), Point(1, 1), Point(1, 0), Point(-1, 0), Point(-1, 1)],
            Look.White, Look.CaseFrame, true);
    }

    internal void Select(int index, int count, bool animate, Pose next)
    {
        if (animate && first == index && pose == next) return;
        selectionStart = Stopwatch.GetTimestamp();
        int step = index - first;
        // Details opens and closes with one movement of the selected case and the camera.
        bool glide = animate && pose != next && step == 0 && (pose == Pose.Details || next == Pose.Details);
        animate = glide || (animate && pose == next && next != Pose.Details && first >= 0 && Math.Abs(step) == 1);
        var kept = glide ? cases[ShelfWindow.Slot(index)] : null;
        if (pose != next)
        {
            overShelf = OnShelf;
            pose = next;
            foreach (var item in cases)
                if (item != kept) item.Hide();
            room.Begin(next);
            if (!glide) room.Move(1);
        }
        else if (gliding) room.Move(1); // Paged on before the movement ended.
        gliding = glide;
        kept?.Hold();
        int previous = visible;
        first = index;
        origin = centre = animate && !glide ? centre : index;
        visible = 0;
        int used = 0;
        IEnumerable<int> range = OnShelf ? ShelfWindow.Visible(index, count)
            : Enumerable.Range(index, Math.Min(pose == Pose.Details ? 1 : Look.Cases, count - index));
        foreach (int i in range)
        {
            indices[visible++] = i;
            used |= 1 << ShelfWindow.Slot(i);
        }
        for (int i = 0; i < cases.Length; ++i)
            if ((used & (1 << i)) == 0) cases[i].Hide();

        for (int slot = visible - 1; slot >= 0; --slot)
        {
            int i = indices[slot];
            var item = cases[ShelfWindow.Slot(i)];
            int old = slot + step;
            if (item == kept) { Bind(i); continue; }
            if (pose == Pose.Details) item.Put(Look.DetailsPosition, Look.DetailsTurn);
            else if (!OnShelf) item.Begin(!animate || glide ? slot : old >= 0 && old < previous ? null : old);
            Bind(i);
            if (OnShelf) item.Place(i - centre);
        }
        // Behind details the covers of the row or the shelf stay loaded for the way back.
        if (OnShelf || (pose == Pose.Details && overShelf)) covers.PlanShelf(index, count, i => game(i).Id);
        else
        {
            var window = new HashSet<string>();
            for (int i = Math.Max(0, first - 2); i < Math.Min(count, first + Look.Cases + 2); ++i)
                window.Add(game(i).Id);
            covers.Keep(window, indices.Take(visible).Select(i => game(i).Id).ToHashSet());
        }
        slide.Begin(animate);
        Refresh();
    }

    // Its cover is another one now, or gone.
    internal void Retry(string id)
    {
        covers.Forget(id);
        Show(id);
    }

    private void Show(string id)
    {
        for (int i = 0; i < visible; ++i)
        {
            int index = indices[i];
            if (game(index).Id != id) continue;
            Renew(index);
            break;
        }
    }

    // The library is a new one. The next Select shows what has changed.
    internal void Renew() => covers.Renew();

    private void Bind(int i)
    {
        var entry = game(i);
        var cover = covers.Load(entry.Id);
        var shape = CaseShapes.Of(Consoles.CaseOf(entry));
        cases[ShelfWindow.Slot(i)].Bind(entry.Title ?? entry.Id, cover, shape, i - first, OnShelf, bodies.Get(shape));
        if (i == first) room.Light(cover.Palette);
    }

    internal void SetPlaying(bool running, int count)
    {
        if (running == playing) return;
        playing = running;
        if (running)
        {
            models.Rest();
            Stage.Scenes?.Rest();
            bodies.Rest(indices.Take(visible).Select(i => CaseShapes.Of(Consoles.CaseOf(game(i))).Model));
            room.Rest();
            slide.Tick(0, true, Move);
            view.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            atlas = view.PositionalShadowAtlasSize;
            // Godot clamps this request to its minimum render target (2 x 2).
            view.Size = Vector2I.One;
            view.PositionalShadowAtlasSize = 0;
            foreach (var item in cases)
                if (visible == 0 || item != cases[ShelfWindow.Slot(first)]) item.Hide();
            covers.Pause(visible == 0 ? null : game(first).Id);
            return;
        }

        // Even an unfocused shelf must be complete before the first return draw.
        view.PositionalShadowAtlasSize = atlas;
        Resize();
        // The large object of another page stands there. The page that needs the cases selects one.
        if (first < 0) return;
        Select(first, count, false, pose);
        for (int i = 0; i < visible; i++) cases[ShelfWindow.Slot(indices[i])].LayoutText();
    }

    // The large picture of the selected game, for the wall behind it. See Room.
    internal void Wall(ImageTexture? picture, bool fits) => room.Wall(picture, fits);

    // Lives: the room moves. Not with reduced motion, and not beside a running game. Seen: somebody is there and nothing lies over it, otherwise it stands still where it is.
    internal void Tick(float delta, bool suspended, bool seen, bool lives)
    {
        slide.Tick(delta, suspended, Move);
        if (suspended) return;
        if (seen && !Stage.Open && room.Live(delta, lives)) Refresh(); // Also without any case: then the old picture has to go.
        Resize();
        UpdateCovers();
        // It was drawn once. Godot's own count, because the first ticks come before the first picture.
        if (first3D != null && Engine.GetFramesDrawn() > 0)
        {
            first3D.QueueFree();
            first3D = null;
            Refresh(); // Or it would stay in a picture that nothing else renews.
        }
    }

    // The canvas is 900 units high and stretched to the window. Render the window's own
    // pixels, otherwise a 1080p screen shows an enlarged 1600 x 900 picture.
    private Vector2I WindowPixels() =>
        (Vector2I)(picture.Size * picture.GetViewportTransform().Scale).Round();

    private void Resize()
    {
        var size = trial ? Look.TrialSize : WindowPixels();
        if (size.X > 0 && size.Y > 0 && view.Size != size)
        {
            // A shelf trial can measure another number of samples at the same spot.
            bool large = size.X * (long)size.Y >= Look.TrialSize.X * Look.TrialSize.Y;
            view.Msaa3D = trial && int.TryParse(OS.GetEnvironment("SOFARO_SHELF_MSAA"), out int samples) ? Look.Samples(samples) : Look.Samples(large ? Look.SamplesAt4K : Look.SamplesBelow4K);
            view.Size = size;
            setup?.Mark("msaa");
            if (Look.Compatibility)
                view.PositionalShadowAtlasSize = large || !originalAtlas ? Look.ShelfShadowAtlas : Look.GlShadowAtlas;
            setup?.Mark("atlas");
            if (setup != null) GD.Print($"Start viewport {size}, MSAA {view.Msaa3D}, atlas {view.PositionalShadowAtlasSize}");
            setup = null;
            Refresh();
        }
    }

    private void UpdateCovers()
    {
        // Bind all identities immediately. Reserve part of the 4 ms budget for Home
        // and drawing, and never upload a texture in the same frame as a selection.
        bool changed = selectionStart != 0;
        long start = changed ? selectionStart : Stopwatch.GetTimestamp();
        selectionStart = 0;
        for (int i = 0; i < visible; ++i)
        {
            // In details there is only one, and its name stands beside it. On a busy PC it would come without its title for one picture.
            if (pose != Pose.Details && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2) return;
            if (cases[ShelfWindow.Slot(indices[i])].LayoutText()) Refresh();
        }
        if (changed || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2) return;
        if (bodies.Poll() is { } came)
        {
            for (int i = 0; i < visible; ++i)
                if (CaseShapes.Of(Consoles.CaseOf(game(indices[i]))).Model == came) Renew(indices[i]);
            return; // The next cover comes with the next picture.
        }
        if (covers.Poll() is string id) Show(id);
    }

    // Its cover or its body has come.
    private void Renew(int index)
    {
        Bind(index);
        var item = cases[ShelfWindow.Slot(index)];
        if (OnShelf && !(gliding && index == first)) item.Place(index - centre);
        item.LayoutText();
        Refresh();
    }

    private void Move(float progress)
    {
        if (gliding)
        {
            var (position, turn) = pose switch
            {
                Pose.Details => (Look.DetailsPosition, Look.DetailsTurn),
                Pose.Shelf => (Look.ShelfPose(0).Position, Look.ShelfPose(0).Turn),
                _ => (Look.Position(0), Look.Turn(0))
            };
            cases[ShelfWindow.Slot(first)].Glide(position, turn, progress);
            room.Move(progress);
            gliding = progress < 1;
            Refresh();
            return;
        }
        centre = Mathf.Lerp(origin, first, progress);
        for (int i = 0; i < visible; ++i)
        {
            var item = cases[ShelfWindow.Slot(indices[i])];
            if (OnShelf) item.Place(indices[i] - centre);
            else item.Move(i, progress);
        }
        Refresh();
    }

    private void Refresh()
    {
        view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        picture.QueueRedraw();
    }

    public void Dispose()
    {
        Stage.Scenes?.Rest();
        models.Dispose();
        bodies.Dispose();
        covers.Dispose();
    }
}
