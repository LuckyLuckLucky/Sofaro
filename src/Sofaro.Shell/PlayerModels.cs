using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// A model of the player, ready to stand on the floor: its foot is at 0, its middle over the point, its front towards the camera.
// Size is that of the real thing on the stage.
// Screen: the display of one of our own models, where the game is seen.
internal sealed record StageModel(Node3D Root, Vector3 Size, StandardMaterial3D[] Materials, MeshInstance3D? Screen = null)
{
    internal bool Ours => Screen != null;
}

// Loads the models of the player beside the screen. The main thread only asks and takes what is ready.
// Lumen gives the folder with its models once the player has imported from it, and null before. Asked on the main thread.
internal sealed class PlayerModels(ModelFolder folder, Func<Func<string?>?> lumen, Func<bool> off, Func<bool> theirs) : IDisposable
{
    private bool first = theirs(); // Those of the player go before ours.
    private const int LargestSide = 1024, Most = 8;
    private readonly Dictionary<(ModelKind, string), (StageModel? Model, long Used)> there = [];
    private readonly List<(ModelKind Kind, string Key)> wanted = [];
    private readonly HashSet<(ModelKind, string)> outdated = []; // Ours, from before models of the player came.
    private (ModelKind Kind, string Key)? loads;
    private Task<StageModel?>? worker;
    private long clock;
    private bool late;
    private bool taken;
    private volatile bool renewed; // Models have just been copied, so what was missing can be there.
    private CancellationTokenSource stop = new();

    // Null: not there yet, or there is none (Known says which).
    internal StageModel? Get(ModelKind kind, string key)
    {
        if (off()) return null;
        if (there.TryGetValue((kind, key), out var one))
        {
            there[(kind, key)] = (one.Model, ++clock);
            return one.Model;
        }
        wanted.Remove((kind, key));
        wanted.Add((kind, key)); // The last one that was asked for comes first.
        return null;
    }

    internal bool Known(ModelKind kind, string key) => off() || there.ContainsKey((kind, key));

    // Once per picture while the stage is open. True: something has come.
    internal bool Poll(Func<StageModel, bool> shown)
    {
        bool news = false;
        if (first != theirs())
        {
            first = !first;
            foreach (var missing in there.Where(one => one.Value.Model == null).Select(one => one.Key).ToArray()) there.Remove(missing);
            outdated.UnionWith(there.Keys);
            late = worker != null; // It still asks in the old order.
        }
        // The one that is just seen goes when the stage has let go of it.
        if (outdated.Count > 0) foreach (var name in outdated.Where(one => there.GetValueOrDefault(one).Model is not { } model || !shown(model)).ToArray())
        {
            outdated.Remove(name);
            if (there.Remove(name, out var gone)) gone.Model?.Root.QueueFree();
        }
        if (worker is { IsCompleted: true } done)
        {
            var key = loads!.Value;
            if (done.IsFaulted) GD.Print($"Model {key.Kind} {key.Key}: {done.Exception!.InnerException!.Message}. Sofaro's own shape is shown.");
            if (renewed)
            {
                renewed = false;
                foreach (var missing in there.Where(one => one.Value.Model == null).Select(one => one.Key).ToArray()) there.Remove(missing);
                foreach (var one in there.Where(one => one.Value.Model is { Ours: true })) outdated.Add(one.Key); // The player can have one for it now.
            }
            // Cut off by a game: nobody knows yet whether there is one, so it is asked again.
            if (late && done.IsCompletedSuccessfully) done.Result?.Root.QueueFree();
            else if (!done.IsCanceled) there[key] = (done.IsFaulted ? null : done.Result, ++clock);
            late = false; // The stage asks again as long as it wants it.
            (worker, loads, news) = (null, null, true);
            foreach (var (old, one) in there.Where(one => one.Value.Model is { } model && !shown(model)).OrderByDescending(one => one.Value.Used).Skip(Most).ToArray())
            {
                one.Model!.Root.QueueFree();
                there.Remove(old);
            }
        }
        if (worker == null && wanted.Count > 0)
        {
            var next = wanted[^1];
            wanted.RemoveAt(wanted.Count - 1);
            if (wanted.Count > Most) wanted.RemoveRange(0, wanted.Count - Most);
            if (there.ContainsKey(next)) return news;
            loads = next;
            var from = taken ? null : lumen();
            taken |= from != null;
            var (token, theirsFirst) = (stop.Token, first);
            worker = Task.Run(() =>
            {
                // It takes a second or two, once, and the stage waits for it: without it every console would first show a stand-in.
                try
                {
                    if (from?.Invoke() is { } models && folder.TakeOnce(models, line => GD.Print(line), token) is { } count)
                    {
                        GD.Print($"{count} models of Lumen were copied");
                        renewed = true;
                    }
                }
                // Whatever is wrong with Lumen's folder, the model that was asked for can still be there.
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) { GD.Print($"The models of Lumen: {error.Message}"); }
                // The one the player wants to see first, then the other one. Without both the stage shows a simple shape.
                return theirsFirst ? Theirs() ?? Ours() : Ours() ?? Theirs();

                StageModel? Ours() => OwnModels.Find(next.Kind, next.Key) is { } ours ? Load(ours.Content, new(X: -ours.Lean), ours).Model : null;
                StageModel? Theirs()
                {
                    try { return folder.Find(next.Kind, next.Key, token) is { } found ? Fitting(found, next.Kind) : null; }
                    catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                    {
                        GD.Print($"Model {next.Kind} {next.Key}: {error.Message}. Sofaro's own is shown.");
                        return null;
                    }
                }
            }, token);
        }
        return news;
    }

    // A game starts. The models need more memory of the graphics card than all covers, and nobody sees them now.
    internal void Rest()
    {
        stop.Cancel();
        stop = new();
        taken = false;
        wanted.Clear();
        foreach (var one in there.Where(one => one.Value.Model != null).ToArray())
        {
            one.Value.Model!.Root.QueueFree();
            there.Remove(one.Key);
        }
    }

    // What the file of the pose does not say, the model shows by itself: a black one is lifted, one on its edge is turned.
    private static StageModel Fitting(PlayerModel found, ModelKind kind)
    {
        var content = ModelContent.Read(found.File);
        var (model, light) = Load(content, found.Pose);
        if (kind != ModelKind.Console) return model;
        var pose = found.Pose;
        if (pose.Lift == 0 && light < Look.ModelDark && !Look.LiesFlat(model.Size.X, model.Size.Y)) pose = pose with { Lift = Look.ModelLift };
        if (Look.StandsOnEdge(model.Size.X, model.Size.Y, model.Size.Z)) pose = pose with { Y = pose.Y + Look.ModelNarrowTurn };
        if (pose == found.Pose) return model;
        model.Root.Free();
        return Load(content, pose).Model;
    }

    // Light: how bright its colours are on average, by the size of its parts.
    private static (StageModel Model, float Light) Load(ModelContent content, ModelPose pose, OwnModel? ours = null)
    {
        using var document = new GltfDocument();
        using var state = new GltfState();
        var error = document.AppendFromBuffer(content.Bare, "", state);
        if (error != Error.Ok || document.GenerateScene(state) is not { } made) throw new InvalidDataException($"the engine cannot read it ({error})");
        List<(MeshInstance3D Mesh, Transform3D Place)> meshes = [];
        Collect(made, Transform3D.Identity);
        if (ours is { Behind: true }) meshes = [.. meshes.SelectMany(one => Parts(one.Mesh, one.Place))];
        var turn = Turn(pose);
        // The case of a game behind a console stands upright: it turns around the lower edge of its front.
        var upright = new Transform3D(turn, Vector3.Zero);
        if (ours is { Behind: true })
        {
            var cases = meshes.Select(one => one.Place * one.Mesh.Mesh.GetAabb()).Where(one => ours.OfCase(one.Position.Y)).ToArray();
            if (cases.Length == 0) throw new InvalidDataException("no case stands behind it");
            var foot = new Vector3(0, ours.Display.Y, cases.Min(one => one.Position.Z));
            var stands = new Basis(Vector3.Right, Mathf.DegToRad(-90));
            upright = new(stands, turn * foot + Vector3.Up * ours.Raised - stands * foot);
        }
        // By their number in the file. Two parts with the same material stay one here too.
        var numbers = state.GetMaterials().Select((material, at) => (material, at)).ToDictionary(one => one.material.GetInstanceId(), one => one.at);
        Dictionary<int, StandardMaterial3D> materials = [];
        Dictionary<ModelPicture, Texture2D?> pictures = [];
        Dictionary<Texture2D, float> lights = []; // How bright each picture is on average.
        Dictionary<int, float> brights = []; // The same for each material.
        double area = 0, light = 0;
        var tone = new Tone(pose);
        var root = new Node3D();
        Aabb? box = null;
        foreach (var (mesh, place) in meshes)
        {
            var solid = Solid(mesh);
            if (solid == null) continue;
            var at = (ours?.OfCase((place * solid.GetAabb()).Position.Y) == true ? upright : new(turn, Vector3.Zero)) * place;
            var part = new MeshInstance3D { Mesh = solid, Transform = at };
            for (int surface = 0; surface < solid.GetSurfaceCount(); surface++)
            {
                var given = solid.SurfaceGetMaterial(surface) as BaseMaterial3D;
                int number = given != null && numbers.TryGetValue(given.GetInstanceId(), out int known) ? known : -1;
                if (!materials.TryGetValue(number, out var own)) materials[number] = own = Material(given, number);
                part.SetSurfaceOverrideMaterial(surface, own);
                float covers = Area(solid.SurfaceGetArrays(surface), at.Basis);
                (area, light) = (area + covers, light + covers * brights[number]);
            }
            root.AddChild(part);
            var size = at * solid.GetAabb();
            box = box is { } all ? all.Merge(size) : size;
        }
        made.Free();
        if (box is not { } whole || whole.Size.Y <= 0 || !whole.Size.IsFinite()) throw new InvalidDataException($"it has no size ({meshes.Count} meshes, {root.GetChildCount()} of them solid, {box?.Size})");
        // As large as the stage allows: flat ones by their width, tall ones by their height.
        float scale = Math.Min(Look.ModelHeight / whole.Size.Y, Look.ModelWidth / Math.Max(whole.Size.X, whole.Size.Z)) * pose.Scale;
        var stand = new Node3D();
        var middle = new Vector3(whole.GetCenter().X, whole.Position.Y, whole.GetCenter().Z);
        root.Transform = new(Basis.Identity.Scaled(Vector3.One * scale), -middle * scale);
        stand.AddChild(root);
        MeshInstance3D? screen = null;
        if (ours?.Display is { } seen) root.AddChild(screen = new() { Mesh = new QuadMesh { Size = new(seen.Width, seen.Height) }, Transform = upright * new Transform3D(new Basis(Vector3.Right, Mathf.DegToRad(seen.Turn)), new(seen.X, seen.Y, seen.Z)) });
        return (new(stand, whole.Size * scale, [.. materials.Values], screen), area > 0 ? (float)(light / area) : 1);

        static float Area(Godot.Collections.Array arrays, Basis basis)
        {
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var order = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            int count = order.Length > 0 ? order.Length : points.Length;
            double sum = 0;
            Vector3 At(int i) => points[order.Length > 0 ? order[i] : i];
            for (int i = 0; i + 2 < count; i += 3)
            {
                var a = At(i);
                sum += (basis * (At(i + 1) - a)).Cross(basis * (At(i + 2) - a)).Length();
            }
            return double.IsFinite(sum) ? (float)(sum / 2) : 0;
        }

        // One mesh for each surface, so that the case can be turned without its console.
        static IEnumerable<(MeshInstance3D, Transform3D)> Parts(MeshInstance3D from, Transform3D place)
        {
            for (int i = 0; i < from.Mesh.GetSurfaceCount(); i++)
            {
                var one = new ArrayMesh();
                one.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, from.Mesh.SurfaceGetArrays(i));
                one.SurfaceSetMaterial(0, from.GetActiveMaterial(i));
                var part = new MeshInstance3D { Mesh = one };
                from.AddChild(part); // It goes with the scene that was read.
                yield return (part, place);
            }
        }

        // Without its glass. Drawn as something solid it would hide what lies behind it, and see-through parts need a shader of their own.
        static Mesh? Solid(MeshInstance3D from)
        {
            int count = from.Mesh.GetSurfaceCount();
            int[] stay = [.. Enumerable.Range(0, count).Where(i => from.GetActiveMaterial(i) is not BaseMaterial3D { Transparency: not BaseMaterial3D.TransparencyEnum.Disabled, AlbedoColor.A: < .6f })];
            if (stay.Length == count) return from.Mesh;
            if (stay.Length == 0 || from.Mesh is not ArrayMesh all) return null;
            foreach (int i in Enumerable.Range(0, count).Except(stay).OrderDescending()) all.SurfaceRemove(i);
            return all;
        }

        void Collect(Node node, Transform3D place)
        {
            if (node is Node3D here) place *= here.Transform;
            if (node is MeshInstance3D { Mesh: not null, Visible: true } mesh) meshes.Add((mesh, place));
            foreach (var child in node.GetChildren()) Collect(child, place);
        }

        StandardMaterial3D Material(BaseMaterial3D? given, int number)
        {
            var picture = number >= 0 && number < content.Pictures.Length ? content.Pictures[number] : null;
            Texture2D? texture = null;
            if (picture is { } bytes && !pictures.TryGetValue(bytes, out texture)) pictures[bytes] = texture = Picture(content.Data.AsSpan(bytes.Start, bytes.Length), tone, lights);
            var colour = given?.AlbedoColor ?? Look.White;
            brights[number] = colour.Luminance * (texture == null ? 1 : lights[texture]);
            // Ours are painted for the lamps of the room, one of a player is not.
            var own = Look.Material(ours != null ? colour with { A = 1 } : texture == null ? tone.Even(tone.Of(colour)) : tone.Even(colour with { A = 1 }, lights[texture]), Math.Clamp(given?.Roughness ?? .5f, .25f, .9f));
            own.AlbedoTexture = texture;
            // A part of ours that is a lamp, or stands in the light of one, shines by itself: into a case no lamp of the room comes.
            if (ours != null && given?.ResourceName?.StartsWith("lit", StringComparison.Ordinal) == true) (own.EmissionTexture, own.EmissionEnergyMultiplier, own.Emission) = (texture, Look.LitPower, texture == null ? colour with { A = 1 } : own.Emission);
            if (picture is { } moved) (own.Uv1Scale, own.Uv1Offset) = (new(moved.Scale.X, moved.Scale.Y, 1), new(moved.Offset.X, moved.Offset.Y, 0));
            return own;
        }
    }

    private static Basis Turn(ModelPose pose) => new Basis(Vector3.Back, Mathf.DegToRad(pose.Z)) * new Basis(Vector3.Up, Mathf.DegToRad(pose.Y)) * new Basis(Vector3.Right, Mathf.DegToRad(pose.X));

    private static Texture2D? Picture(ReadOnlySpan<byte> data, Tone tone, Dictionary<Texture2D, float> lights)
    {
        bool png = data.Length > 4 && data[0] == 0x89;
        // A small file can unpack to gigabytes.
        try { CoverWorker.CheckSize(data, png); }
        catch (InvalidDataException) { return null; }
        using var image = new Image();
        var error = data.Length > 4 && data[0] == 0x89 && data[1] == (byte)'P' ? image.LoadPngFromBuffer(data)
            : data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8 ? image.LoadJpgFromBuffer(data) : Error.FileUnrecognized;
        if (error != Error.Ok || image.IsEmpty())
        {
            // Godot gives up at a small fault that everybody else forgives, and the model would stand there without its colours.
            if (!OperatingSystem.IsWindows() || Platform.Windows.WindowsPicture.Read(data) is not { } other) return null;
            image.SetData(other.Width, other.Height, false, Image.Format.Rgba8, other.Points);
        }
        int side = Math.Max(image.GetWidth(), image.GetHeight());
        if (side > LargestSide) image.Resize(Math.Max(1, image.GetWidth() * LargestSide / side), Math.Max(1, image.GetHeight() * LargestSide / side), Image.Interpolation.Bilinear);
        image.Convert(Image.Format.Rgba8);
        var points = image.GetData();
        float light = tone.Change(points);
        image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, points);
        image.GenerateMipmaps();
        var made = ImageTexture.CreateFromImage(image);
        lights[made] = light;
        return made;
    }

    // What the pose says about the colours.
    private sealed class Tone(ModelPose pose)
    {
        private bool Any => pose.Grey > 0 || pose.Lift > 0;

        // The lamps of the room are made for covers. A white console would be a spot without any shape, and white is what half of them are.
        internal Color Even(Color colour, float light = 1)
        {
            float bright = colour.Luminance * light;
            return bright <= Look.ModelBright ? colour : (colour * (Look.ModelBright / bright)) with { A = 1 };
        }

        internal Color Of(Color colour)
        {
            float grey = colour.Luminance;
            Color One(Color c) => new(Mix(c.R, grey), Mix(c.G, grey), Mix(c.B, grey));
            return Any ? One(colour) : colour with { A = 1 };
        }

        private float Mix(float value, float grey)
        {
            value += (grey - value) * pose.Grey;
            return value + (.78f - value) * pose.Lift;
        }

        // Gives how bright the picture is on average.
        internal float Change(byte[] points)
        {
            double sum = 0;
            for (int i = 0; i + 3 < points.Length; i += 4)
            {
                float grey = (points[i] * .2126f + points[i + 1] * .7152f + points[i + 2] * .0722f) / 255;
                sum += grey;
                if (Any) for (int k = 0; k < 3; k++) points[i + k] = (byte)Math.Clamp(Mix(points[i + k] / 255f, grey) * 255 + .5f, 0, 255);
                points[i + 3] = 255;
            }
            return points.Length == 0 ? 0 : (float)(sum / (points.Length / 4));
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { worker?.Wait(2000); }
        catch (AggregateException) { }
        if (worker is { IsCompletedSuccessfully: true, Result: { } late }) late.Root.QueueFree();
        foreach (var one in there.Values) if (one.Model is { } model && GodotObject.IsInstanceValid(model.Root) && !model.Root.IsInsideTree()) model.Root.Free();
        there.Clear();
    }
}
