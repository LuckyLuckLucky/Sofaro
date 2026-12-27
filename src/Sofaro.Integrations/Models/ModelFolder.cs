using System.Security.Cryptography;
using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Models;

public enum ModelKind { Console, World }

// How a model has to be turned to stand upright and look at the player, in degrees around x, then y, then z. Scale: 1 as large as all others.
// Grey: from 0 to 1, takes away a tint of its colours. Lift: from 0 to .8, makes one that is almost black visible on the dark stage.
public sealed record ModelPose(float X = 0, float Y = 0, float Z = 0, float Scale = 1, float Grey = 0, float Lift = 0);

// A model of the player. Stamp changes with the file, so a new one under the same name is seen.
public sealed record PlayerModel(string File, ModelPose Pose, string Stamp);

// A file that Sofaro's own shape has replaced: exactly this one, known by its length and its SHA-256.
public sealed record ReplacedModel(string Key, long Length, string Sha256, ModelKind Kind = ModelKind.Console);

// The 3D models of the player: "models/consoles/snes.glb" in the folder with Sofaro's data, and beside it "snes.json" with the pose.
// A file for a 3D printer ("snes.stl", "snes.obj") is good too when there is no .glb. What is made of it lies in "models/made" and can be thrown away.
// Sofaro never ships one of them. Whatever is missing or broken is drawn with Sofaro's own shapes.
// Replaced: the files that are as if they were not there. Null: those of Lumen that ours are better than.
public sealed class ModelFolder(string profile, IReadOnlyList<ReplacedModel>? replaced = null)
{
    // Decided on 2026-12-24, the worlds on 2026-12-26. The files stay where they are, and any other file under the same name goes on winning.
    public static IReadOnlyList<ReplacedModel> OfLumen { get; } =
    [
        new("3ds", 761784, "f58621f948cd53656df10d78f8488e0d3e1676a3bc1baf78446b4019772da70f"),
        new("gba", 3512980, "a14764aa609fd8100543fc31531bc755fec7da7d1e09aaed80705292a07e4e79"),
        new("pc", 3879528, "93681dceedeb49814fea65ff54c9e38ab2c5cf14884628bde1cc54d7fe0bacf6", ModelKind.World),
        new("emu", 1565000, "1e0e5b96673f2ba1725120dc58c0de18c600b7d6503a6e408689dc65d1cc23d9", ModelKind.World),
        new("recomp", 2068244, "48ae3ffe37e4c6d494a12df270c87e44f4592e19e0b92f81273e4db76d0e933c", ModelKind.World),
        new("apps", 527784, "ea3b1533136a502d4bcbb0d5c8e9718f59bee24976f798a283d7b8af192e746f", ModelKind.World),
    ];

    private readonly IReadOnlyList<ReplacedModel> replaced = replaced ?? OfLumen;

    public string Root { get; } = Path.Combine(profile, "models");

    private static string Name(ModelKind kind) => kind == ModelKind.Console ? "consoles" : "worlds";

    public string Place(ModelKind kind, string key) => Path.Combine(Root, Name(kind), key + ".glb");

    // Null: there is none. On a worker, because the drive can sleep.
    // Throws InvalidDataException for a file for a 3D printer that is no good.
    public PlayerModel? Find(ModelKind kind, string key, CancellationToken stop = default)
    {
        try
        {
            var file = new FileInfo(Place(kind, key));
            if (!file.Exists || Replaced(file, kind, key)) return Printed(kind, key, stop);
            var pose = Path.ChangeExtension(file.FullName, ".json");
            return new(file.FullName, Read(pose), $"{file.Length} {file.LastWriteTimeUtc.Ticks} {(File.Exists(pose) ? File.GetLastWriteTimeUtc(pose).Ticks : 0)}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private PlayerModel? Printed(ModelKind kind, string key, CancellationToken stop)
    {
        if (PrintFile.Endings.Select(ending => new FileInfo(Path.ChangeExtension(Place(kind, key), ending))).FirstOrDefault(one => one.Exists) is not { } file) return null;
        var pose = Path.ChangeExtension(file.FullName, ".json");
        var colour = Colour(pose);
        var stamp = $"{file.Extension[1..]}-{file.Length}-{file.LastWriteTimeUtc.Ticks}{(colour is { } tint ? $"-{(int)(tint.X * 255)}-{(int)(tint.Y * 255)}-{(int)(tint.Z * 255)}" : "")}";
        var made = Path.Combine(Root, "made", $"{Name(kind)}-{key}.{stamp}.glb");
        if (!File.Exists(made))
        {
            var data = PrintFile.ToGlb(file.FullName, colour, stop);
            Directory.CreateDirectory(Path.GetDirectoryName(made)!);
            // Those of an older file under this name.
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(made)!, $"{Name(kind)}-{key}.*")) File.Delete(old);
            var half = $"{made}.part";
            File.WriteAllBytes(half, data);
            File.Move(half, made, true);
        }
        return new(made, Read(pose), $"{stamp} {(File.Exists(pose) ? File.GetLastWriteTimeUtc(pose).Ticks : 0)}");
    }

    // "color": "#8a8f98" beside the pose, for a file that has only a shape.
    private static System.Numerics.Vector3? Colour(string pose)
    {
        try
        {
            if (!File.Exists(pose)) return null;
            using var json = JsonDocument.Parse(File.ReadAllText(pose), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("color", out var value) || value.ValueKind != JsonValueKind.String) return null;
            if (value.GetString() is not ['#', .. { Length: 6 } digits] || !int.TryParse(digits, System.Globalization.NumberStyles.AllowHexSpecifier, null, out int number)) return null;
            // The numbers in a .glb are light, and those of a screen are bent.
            static float Light(int part) => MathF.Pow(part / 255f, 2.2f);
            return new(Light(number >> 16), Light(number >> 8 & 255), Light(number & 255));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // Reads the whole file only when its name and its length fit already.
    private bool Replaced(FileInfo file, ModelKind kind, string key)
    {
        if (!replaced.Any(one => one.Kind == kind && one.Key == key && one.Length == file.Length)) return false;
        using var data = file.OpenRead();
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));
        return replaced.Any(one => one.Kind == kind && one.Key == key && one.Length == file.Length && one.Sha256 == hash);
    }

    // The same words as in Lumen, so its files fit as they are. Anything odd in it is as if it were not there.
    public static ModelPose Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return new();
            using var json = JsonDocument.Parse(File.ReadAllText(file), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new();
            float Number(string name, float otherwise, float least, float most) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float number) && number >= least && number <= most ? number : otherwise;
            float x = Number("rotateX", 0, -360, 360), z = Number("rotateZ", 0, -360, 360);
            // Which way of the file is up. Lumen turns that first. With another turn after it, only the ones around the same axis can be added.
            var up = root.TryGetProperty("flip", out var flip) && flip.ValueKind == JsonValueKind.True ? "-y"
                : root.TryGetProperty("up", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()!.Trim().ToLowerInvariant() : "y";
            (x, z) = up switch { "-y" => (x + 180, z), "z" => (x - 90, z), "-z" => (x + 90, z), "x" when x == 0 => (x, z + 90), "-x" when x == 0 => (x, z - 90), _ => (x, z) };
            return new(x, Number("rotateY", 0, -360, 360), z, Number("scale", 1, .1f, 5), Number("desat", 0, 0, 1), Number("lift", 0, 0, .8f));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    // Once for good: a model that the player deletes here must not come back at every start. Null: it was done before, or it is not whole.
    public int? TakeOnce(string from, Action<string> log, CancellationToken stop)
    {
        var note = Path.Combine(Root, "from-lumen.txt");
        try
        {
            if (File.Exists(note) || !Directory.Exists(from)) return null;
            var (taken, whole) = Take(from, log, stop);
            if (!whole) return taken; // A full disk or a file that is held: the rest comes the next time.
            Directory.CreateDirectory(Root);
            File.WriteAllText(note, $"The models in {from} were copied on {DateTime.Now:yyyy-MM-dd}. Delete this file to have them copied again.");
            return taken;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"The models of Lumen were not taken: {error.Message}");
            return null;
        }
    }

    // Takes over the models of Lumen, once for each. What the player has put here stays. From is only read.
    // Taken says how many came. Whole is false when one could not be copied now. One that is no good is no reason to come back.
    public (int Taken, bool Whole) Take(string from, Action<string> log, CancellationToken stop)
    {
        int taken = 0;
        bool whole = Directory.Exists(from);
        foreach (var (source, kind, key) in Of(from))
        {
            stop.ThrowIfCancellationRequested();
            var to = Place(kind, key);
            try
            {
                if (File.Exists(to)) continue;
                if (Replaced(new(source), kind, key))
                {
                    log($"The model {source} was not taken, Sofaro's own shape is shown instead.");
                    continue;
                }
                if (ModelFile.Check(source).Problem is { } problem)
                {
                    log($"The model {source} was not taken, {problem}.");
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                // The pose first: a model without it would stand on its head until the next time.
                var pose = Path.ChangeExtension(source, ".json");
                if (File.Exists(pose) && !File.Exists(Path.ChangeExtension(to, ".json"))) File.Copy(pose, Path.ChangeExtension(to, ".json"));
                var half = to + ".part";
                File.Copy(source, half, true);
                File.Move(half, to);
                taken++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                whole = false;
                log($"The model {source} was not taken: {error.Message}");
            }
        }
        return (taken, whole);
    }

    // Lumen: "_konsolen/snes.glb" or "_konsolen/snes/any name.glb" for a console, "_hub/pc.glb" for a world. Its cases ("snes/modell.glb")
    // are left there: ours carry the cover of every game.
    private static IEnumerable<(string File, ModelKind Kind, string Key)> Of(string root)
    {
        foreach (var (folder, kind) in new[] { ("_konsolen", ModelKind.Console), ("_hub", ModelKind.World) })
        {
            var place = Path.Combine(root, folder);
            foreach (var file in Files(place)) if (Key(Path.GetFileNameWithoutExtension(file)) is { } key) yield return (file, kind, key);
            foreach (var inner in Folders(place)) if (Key(Path.GetFileName(inner)) is { } key && Files(inner).FirstOrDefault() is { } file) yield return (file, kind, key);
        }
    }

    // Only names that Sofaro would give a file itself, so nothing is copied that is never used.
    private static string? Key(string name) => name.ToLowerInvariant() is var key && key.Length is > 0 and < 40 && key.All(char.IsAsciiLetterOrDigit) ? key : null;

    private static string[] Files(string folder) => List(() => Directory.GetFiles(folder, "*.glb"));
    private static string[] Folders(string folder) => List(() => Directory.GetDirectories(folder));

    private static string[] List(Func<string[]> read)
    {
        try { return [.. read().Order(StringComparer.OrdinalIgnoreCase)]; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
