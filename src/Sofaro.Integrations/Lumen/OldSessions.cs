using System.Globalization;
using System.Text.Json;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Lumen;

// One session from before Sofaro. Game is the id that Playnite gave it.
public sealed record OldSession(string Game, DateTimeOffset Start, long Seconds);

/// <summary>When the games were played before Sofaro. Lumen wrote every session into one file, those of the extension GameActivity too. That file is only read, and
/// what it says is kept once beside the library: Playnite can be gone later.</summary>
public static class OldSessions
{
    private const long Longest = 7 * 24 * 3600, Largest = 64L << 20;
    private const int Most = 200_000;

    private static string Place(string profile) => Path.Combine(profile, "sessions-before.json");

    // Those that were kept. Empty without any.
    public static OldSession[] Kept(string profile) => CacheFile.Read<OldSession[]>(Place(profile)) is { } all ? [.. all.Where(one => one is { Game: not null, Seconds: > 0 })] : [];

    // Called with every import. What was kept once stays, also when Lumen was removed or begun anew, and what is new comes to it.
    public static void Keep(string profile, PlayniteFolder playnite)
    {
        try
        {
            if (Path.Combine(playnite.Lumen, "sitzungen.json") is var file && new FileInfo(file) is not { Exists: true, Length: > 0 and <= Largest }) return;
            var found = Parse(OtherFile.Read(file), DateTimeOffset.UtcNow);
            // Read once. When somebody holds it right now, nothing is changed, and the next import tries again. Only a damaged one is put aside.
            OldSession[]? kept = [];
            if (File.Exists(Place(profile)))
            {
                var data = File.ReadAllBytes(Place(profile));
                try { kept = JsonSerializer.Deserialize<OldSession[]>(data); }
                catch (JsonException) { kept = null; }
                if (kept == null) File.Move(Place(profile), $"{Place(profile)}.damaged-{Guid.NewGuid():N}");
                kept = [.. (kept ?? []).Where(one => one is { Game: not null, Seconds: > 0 })];
            }
            // A session that was still running when it was read has the same start and more seconds later.
            OldSession[] all = [.. kept.Concat(found).GroupBy(one => (one.Game, one.Start)).Select(same => same.MaxBy(one => one.Seconds)!).OrderBy(one => one.Start)];
            if (!all.SequenceEqual(kept)) CacheFile.Write(Place(profile), all);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { System.Diagnostics.Trace.TraceWarning($"Old sessions: {error.GetType().Name}"); }
    }

    // [{"G":"id","S":"/Date(1766848827089)/","E":3600}], as the serializer of Lumen writes it. What makes no sense is left out.
    internal static OldSession[] Parse(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        if (data is [0xef, 0xbb, 0xbf, ..]) data = data[3..];
        var reader = new Utf8JsonReader(data);
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
        HashSet<OldSession> all = [];
        foreach (var one in document.RootElement.EnumerateArray().Take(Most))
        {
            if (one.ValueKind != JsonValueKind.Object || !one.TryGetProperty("G", out var game) || game.ValueKind != JsonValueKind.String || !Guid.TryParse(game.GetString(), out var id)
                || !one.TryGetProperty("S", out var start) || start.ValueKind != JsonValueKind.String || When(start.GetString()!) is not { } at
                || !one.TryGetProperty("E", out var seconds) || seconds.ValueKind != JsonValueKind.Number || !seconds.TryGetInt64(out long length) || length is <= 0 or > Longest) continue;
            // From before Playnite, or from a clock that was wrong.
            if (at.Year < 2000 || at > now.AddDays(1)) continue;
            all.Add(new(id.ToString(), at, length));
        }
        return [.. all.OrderBy(one => one.Start)];
    }

    private static DateTimeOffset? When(string text)
    {
        if (text.StartsWith("/Date(", StringComparison.Ordinal) && text.EndsWith(")/", StringComparison.Ordinal))
            return long.TryParse(text.AsSpan(6, text.Length - 8), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ms) && ms is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at.ToUniversalTime() : null;
    }
}
