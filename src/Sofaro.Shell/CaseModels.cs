using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// One of our own cases, as large as its shape says. All games in this case share it, whatever its plastic.
internal sealed record CaseModel(ArrayMesh Mesh, Texture2D Sheet) : IDisposable
{
    // A case that is still seen keeps both.
    public void Dispose()
    {
        Mesh.Dispose();
        Sheet.Dispose();
    }
}

// Reads our own cases beside the screen, one after the other. Until one is there the case is drawn from its measures, which are the same.
// Only on the main thread, except for the reading.
internal sealed class CaseModels : IDisposable
{
    private const int MostInGame = 3, Most = 12; // More than can be seen at once. About two megabytes each.
    private readonly Dictionary<string, (CaseModel? Model, long Used)> there = new(StringComparer.Ordinal); // By the name of the model.
    private readonly List<CaseShape> wanted = [];
    private CaseShape? loads;
    private Task<CaseModel?>? worker;
    private long clock;

    // Null: not there yet, or there is none.
    internal CaseModel? Get(CaseShape shape)
    {
        if (shape.Model == null) return null;
        if (there.TryGetValue(shape.Model, out var one))
        {
            there[shape.Model] = (one.Model, ++clock);
            return one.Model;
        }
        if (loads?.Model != shape.Model && !wanted.Exists(one => one.Model == shape.Model)) wanted.Add(shape);
        return null;
    }

    // It is there, there is none, or it could not be read. Otherwise it still comes.
    internal bool Known(CaseShape shape) => shape.Model == null || there.ContainsKey(shape.Model);

    // Once per picture. The name of the model that has just come.
    internal string? Poll()
    {
        string? came = null;
        if (worker is { IsCompleted: true } done)
        {
            var name = loads!.Model!;
            if (done.IsFaulted) GD.Print($"Case {name}: {done.Exception!.InnerException!.Message}. It is drawn from its measures.");
            there[name] = (done.IsFaulted ? null : done.Result, ++clock);
            if (there[name].Model != null) came = name;
            (worker, loads) = (null, null);
            foreach (var (old, one) in there.Where(one => one.Value.Model != null).OrderByDescending(one => one.Value.Used).Skip(Most).ToArray())
            {
                one.Model!.Dispose();
                there.Remove(old);
            }
        }
        if (worker == null && wanted.Count > 0)
        {
            var next = loads = wanted[0];
            wanted.RemoveAt(0);
            worker = Task.Run(() => OwnCases.Read(next.Model!) is { } found ? Made(found, next) : null);
        }
        return came;
    }

    // A game starts, and nobody sees the cases now. The first few of those that were just seen stay: they are the first thing after the game,
    // and a case that changes its shape before the eyes of the player looks broken.
    internal void Rest(IEnumerable<string?> seen)
    {
        wanted.Clear();
        var stay = seen.OfType<string>().Distinct().Take(MostInGame).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, one) in there.Where(one => !stay.Contains(one.Key)).ToArray())
        {
            one.Model?.Dispose();
            there.Remove(name);
        }
    }

    private static CaseModel Made(OwnCase from, CaseShape shape)
    {
        // The cover lies where the shape says, so the file has to be as large as the shape.
        float scale = shape.Height / from.Size.Y;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = Vectors(from.Places, scale);
        arrays[(int)Mesh.ArrayType.Normal] = Vectors(from.Normals, 1);
        arrays[(int)Mesh.ArrayType.TexUV] = Enumerable.Range(0, from.Sheet.Length / 2).Select(i => new Vector2(from.Sheet[i * 2], from.Sheet[i * 2 + 1])).ToArray();
        arrays[(int)Mesh.ArrayType.Index] = from.Order;
        using var image = new Image();
        var error = image.LoadJpgFromBuffer(from.Picture);
        if (error != Error.Ok || image.IsEmpty()) throw new InvalidDataException($"its picture cannot be read ({error})");
        image.GenerateMipmaps();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return new(mesh, ImageTexture.CreateFromImage(image));
    }

    private static Vector3[] Vectors(float[] all, float scale)
    {
        var made = new Vector3[all.Length / 3];
        for (int i = 0; i < made.Length; i++) made[i] = new Vector3(all[i * 3], all[i * 3 + 1], all[i * 3 + 2]) * scale;
        return made;
    }

    public void Dispose()
    {
        try { worker?.Wait(2000); }
        catch (AggregateException) { }
        if (worker is { IsCompletedSuccessfully: true, Result: { } late }) late.Dispose();
        Rest([]);
    }
}
