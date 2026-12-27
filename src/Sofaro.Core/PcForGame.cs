using System.Text.Json;

namespace Sofaro.Core;

// What of Windows a game can have for itself. A value is a text that the same class understands again.
public interface IPcState
{
    // Which screen it is about, for what each screen has for itself. Empty for the rest. The main one is that of a new game.
    string Place(string what);
    // Null: this PC does not have it, that screen is not there, or nobody can say right now.
    string? Get(string what, string place);
    bool Set(string what, string place, string value);
    // Whether it could be set to this now. Choices is only what is worth offering.
    bool Has(string what, string place, string value);
    (string Value, string Name)[] Choices(string what);
}

/// <summary>Screen, HDR and sound of one game: set before its start and put back after it, also when Sofaro or the PC went down meanwhile. What stood
/// there before is on the disk before anything is changed. All of it waits for Windows, so it belongs on a worker, one call after the other.</summary>
public sealed class PcForGame(IPcState pc, string file, Action<string>? log = null)
{
    public const string FileName = "pc-before-game.json";
    public const string Screen = "screen", Hdr = "hdr", Sound = "sound"; // Names of options in the library.
    public static readonly string[] All = [Screen, Hdr, Sound]; // The order in which they are set. Back it goes the other way round.

    // During: every value that Sofaro has set or was about to set, or it would take one of its own for the choice of somebody else.
    // Doubt: at the last look something else stood there.
    private sealed record Step(string What, string Place, string Before, string[] During, bool Doubt = false);
    private sealed record Note(int Version, Step[] Steps);

    // Something may still be as a game wanted it.
    public bool Owes => File.Exists(file);

    // Null when all went well, or a line for the player. It never keeps a game from starting.
    public string? Apply(IReadOnlyDictionary<string, string> wanted)
    {
        Restore();
        // What a game before it could not give back is still owed. Its first value counts, and it keeps nothing else from being set.
        List<Step> steps = [.. Read(out var unread)];
        if (unread != null) return unread;
        int owed = steps.Count;
        List<string> missing = [];
        List<(string What, string Place, string Value, string Now)> plan = [];
        foreach (var what in All)
            if (wanted.TryGetValue(what, out var value))
            {
                var place = pc.Place(what);
                var now = pc.Get(what, place);
                int old = steps.FindIndex(step => step.What == what && step.Place == place);
                // Somebody else has chosen what stands there now, so that is what comes back.
                if (old >= 0 && now != null && !steps[old].During.Contains(now) && now != steps[old].Before)
                {
                    steps.RemoveAt(old);
                    old = -1;
                }
                if (now == value && old < 0) continue;
                // Never away from something that could not be set again.
                if (now == null || !pc.Has(what, place, value) || old < 0 && !pc.Has(what, place, now))
                {
                    missing.Add(what);
                    continue;
                }
                if (old >= 0) steps[old] = steps[old] with { During = [.. steps[old].During.Append(value).Distinct()], Doubt = false };
                else steps.Add(new(what, place, now, [value]));
                plan.Add((what, place, value, now));
            }
        if (plan.Count == 0) return Missing();
        if (!Write(steps)) return owed > 0 ? "Screen and sound could not be put back yet" : "Screen and sound stayed as they are: the way back could not be noted";
        bool other = false;
        foreach (var (what, place, value, now) in plan)
        {
            bool set = pc.Set(what, place, value);
            var got = pc.Get(what, place);
            if (got == value) continue;
            // Windows can say it in its own way: a screen that was set to 60 Hz then has 59. That is what must be found again later.
            if (set && got != null && got != now)
            {
                int at = steps.FindIndex(step => step.What == what && step.Place == place);
                steps[at] = steps[at] with { During = [.. steps[at].During, got] };
                other = true;
            }
            else missing.Add(what);
        }
        if (other) Write(steps);
        return Missing();

        string? Missing() => missing.Count == 0 ? null : $"{Name(missing[0])} could not be set for this game";
    }

    // The same after a game, after a start that did not happen, and at the start of Sofaro.
    public string? Restore()
    {
        var steps = Read(out var unread);
        if (steps.Length == 0) return unread;
        List<Step> left = [];
        string? problem = null;
        bool doubts = false;
        foreach (var step in steps.Reverse())
        {
            var now = pc.Get(step.What, step.Place);
            if (now != null && !step.During.Contains(now))
            {
                // Before it was set the PC went down.
                if (now == step.Before && step.What != Sound) continue;
                // The player has chosen something else meanwhile. That stays. But when the headset was only switched off, Windows went on to
                // something else by itself, and would come back to the headset another day.
                if (step.What != Sound || pc.Has(Sound, step.Place, step.During[^1]))
                {
                    if (now == step.Before || step.Doubt) continue;
                    // Or the game did it, and puts it back a moment after its end. So there is a second look.
                    left.Insert(0, step with { Doubt = true });
                    doubts = true;
                    continue;
                }
            }
            // The screen or the television is off. It is tried again, and there is nothing to say about it.
            if (now == null || !pc.Has(step.What, step.Place, step.Before))
            {
                left.Insert(0, step);
                continue;
            }
            bool set = pc.Set(step.What, step.Place, step.Before);
            var got = pc.Get(step.What, step.Place);
            if (set && got != null && (got == step.Before || !step.During.Contains(got))) continue;
            left.Insert(0, step);
            problem = $"{Name(step.What)} could not be put back";
        }
        if (left.Count == 0) Delete();
        else if (left.Count < steps.Length || doubts) Write(left);
        return problem;
    }

    private Step[] Read(out string? problem)
    {
        problem = null;
        if (!Owes) return [];
        try
        {
            if (JsonSerializer.Deserialize<Note>(File.ReadAllBytes(file)) is not { Version: 1, Steps: { } all } || all.Any(step => step is not { What: not null, Place: not null, Before: not null, During.Length: > 0 })) throw new JsonException("not a note");
            if (all.Length == 0) Delete();
            return all;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            // Nobody knows any more what stood there. Kept for a look, or it would be tried for ever.
            log?.Invoke($"The note about screen and sound is damaged: {error.Message}");
            try { File.Move(file, file + ".damaged", overwrite: true); }
            catch (Exception other) when (other is IOException or UnauthorizedAccessException) { }
            problem = "Screen and sound may still be as the last game wanted them";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem = "Screen and sound could not be put back yet"; }
        return [];
    }

    private void Delete()
    {
        try { File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { log?.Invoke($"The note about screen and sound: {error.Message}"); }
    }

    private bool Write(List<Step> steps)
    {
        var temp = file + ".new";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Note(1, [.. steps]));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"The note about screen and sound could not be written: {error.Message}");
            return false;
        }
    }

    private static string Name(string what) => what switch { Screen => "The resolution", Hdr => "HDR", _ => "The sound output" };
}

// Sets it beside the picture before a start, and puts it back as soon as no game runs any more, whatever the reason.
public sealed class PcTurns(PcForGame pc, TimeProvider time)
{
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(5), Rests = TimeSpan.FromMilliseconds(500), Again = TimeSpan.FromSeconds(10);
    private sealed record Done(string? Problem, bool Owes);
    private static readonly Task<Done> nothing = Task.FromResult(new Done(null, false));
    private Task<Done> work = nothing;
    private (string Game, long Since)? wanted;
    private long? idle; // Since when no game runs, and since the last try.
    private TimeSpan rests = Rests;
    private bool owes = true, restores; // Owes until somebody has looked: Sofaro can have ended during a game.

    // What runs beside the picture right now. The tests wait for it.
    public Task Work => work;

    // One line for home. Null when all is well.
    public string? Problem { get; private set; }

    // Once per frame while a start is wanted. True when it can go ahead. Nothing to set: at once, and nothing is touched.
    public bool Ready(string game, IReadOnlyDictionary<string, string> options)
    {
        (idle, rests) = (null, Rests);
        if (options.Count == 0 && !owes)
        {
            // The line about the game before has been there long enough.
            if (work.IsCompleted) work = nothing;
            return true;
        }
        if (wanted?.Game != game)
        {
            wanted = (game, time.GetTimestamp());
            (owes, restores) = (true, false);
            var values = options.ToDictionary();
            Then(() => pc.Apply(values));
        }
        return work.IsCompleted || time.GetElapsedTime(wanted.Value.Since) >= Longest;
    }

    // Every frame. Free: no game runs and none is being started.
    public void Tick(bool free)
    {
        if (work.IsCompletedSuccessfully)
        {
            Problem = work.Result.Problem;
            // What could not be put back, because the television is off for example, stays owed.
            if (restores) (owes, restores) = (work.Result.Owes, false);
        }
        if (!free)
        {
            (idle, rests) = (null, Rests);
            return;
        }
        // A start can be taken back and given again in the same moment.
        idle ??= time.GetTimestamp();
        if (!owes || !work.IsCompleted || time.GetElapsedTime(idle.Value) < rests) return;
        (wanted, restores, idle, rests) = (null, true, time.GetTimestamp(), Again);
        // What could not be set is read only now: over the start nobody saw it.
        var before = Problem?.EndsWith("for this game", StringComparison.Ordinal) == true ? Problem : null;
        Then(() => pc.Restore() ?? before);
    }

    private void Then(Func<string?> next) => work = work.ContinueWith(_ =>
    {
        var problem = next();
        return new Done(problem, pc.Owes);
    }, TaskScheduler.Default);

    // Sofaro closes. With a game that still runs HDR and sound stay as they are, and the next start of Sofaro puts them right. The resolution
    // Windows takes back by itself then, because it belongs to Sofaro.
    public void Close(bool free)
    {
        if (free && owes) Then(pc.Restore);
        try { work.Wait(3000); }
        catch (AggregateException) { }
    }
}
