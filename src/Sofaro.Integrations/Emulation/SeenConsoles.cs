using System.Collections.Concurrent;
using System.Text.Json;

namespace Sofaro.Integrations.Emulation;

/// <summary>Remembers what the first bytes of a file have said, also over a restart: a large library is opened once and not at every start. A file that is changed is looked at again.
/// Without a place to keep it, it is remembered until Sofaro ends.</summary>
internal sealed class SeenConsoles(string? keep)
{
    // Raised when FirstBytes learns something: then everything is looked at once more.
    internal const int Rules = 2;
    private const long Longest = 64 << 20;
    private sealed record Kept(int Rules, Dictionary<string, Seen> Files);
    private sealed record Seen(long Size, long Changed, string? Console, string? Parts = null); // Parts: the files that a list names.

    // Several searches can run after another, and without a place they share what they know.
    private static readonly ConcurrentDictionary<string, Seen> Shared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Seen> now = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Seen>? before;
    private bool changed;

    /// <summary>The console a file is for, null when it does not say so. A file that cannot be read says nothing this time.</summary>
    public string? Of(FileInfo file)
    {
        Remember();
        var parts = Parts(file);
        if (now.TryGetValue(file.FullName, out var one) || before!.TryGetValue(file.FullName, out one) || Shared.TryGetValue(file.FullName, out one))
            if (one.Size == file.Length && one.Changed == file.LastWriteTimeUtc.Ticks && one.Parts == parts)
            {
                now[file.FullName] = one;
                return one.Console;
            }
        if (Look(file, parts) is not { } seen) return null;
        changed = true;
        return (now[file.FullName] = seen).Console;
    }

    /// <summary>What was kept is known from now on, also to Glance.</summary>
    public void Remember()
    {
        if (before != null) return;
        before = Load();
        foreach (var (path, one) in before) Shared.TryAdd(path, one);
    }

    /// <summary>The same for who has no place to keep it: what any search has seen since Sofaro began counts.</summary>
    public static string? Glance(FileInfo file)
    {
        var parts = Parts(file);
        return (Shared.TryGetValue(file.FullName, out var one) && one.Size == file.Length && one.Changed == file.LastWriteTimeUtc.Ticks && one.Parts == parts ? one : Look(file, parts))?.Console;
    }

    private static string? Parts(FileInfo file)
    {
        try { return GameParts.IsInCloud(file) ? null : GameParts.Stamp(file.FullName); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // The only place that opens a file. Null: it says nothing this time.
    private static Seen? Look(FileInfo file, string? parts)
    {
        if (GameParts.IsInCloud(file)) return null;
        string? console;
        try { console = FirstBytes.Console(file.FullName); }
        // Damaged for good, or a way of packing that is not known here.
        catch (Exception error) when (error is InvalidDataException or NotSupportedException) { console = null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        return Shared[file.FullName] = new(file.Length, file.LastWriteTimeUtc.Ticks, console, parts);
    }

    /// <summary>After a search. Whole: everything was looked at, so what was not asked for is gone. It is only a help, so it never fails.</summary>
    public void Save(bool whole)
    {
        if (keep == null || before == null) return;
        if (!whole) foreach (var (path, one) in before) now.TryAdd(path, one);
        if (!changed && now.Count == before.Count) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
            File.WriteAllBytes(keep + ".part", JsonSerializer.SerializeToUtf8Bytes(new Kept(Rules, now)));
            File.Move(keep + ".part", keep, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private Dictionary<string, Seen> Load()
    {
        try
        {
            if (keep != null && new FileInfo(keep) is { Exists: true, Length: < Longest } && JsonSerializer.Deserialize<Kept>(File.ReadAllBytes(keep)) is { Rules: Rules, Files: { } files } && files.Values.All(one => one != null))
                return new(files, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }
}
