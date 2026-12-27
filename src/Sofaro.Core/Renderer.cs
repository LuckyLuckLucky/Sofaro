using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sofaro.Core;

// Automatic is OpenGL until the others are safe on every PC.
public enum RendererChoice { Automatic, OpenGL, Vulkan, Direct3D12 }
// Trying is written before the start. Found by a later start, it means that nobody was left to write how it ended.
public enum RendererStatus { Trying, Good, Failed }
public enum RendererReason { None, NotStarted, NoPicture, Silent, Crashed, Closing, Frozen, NotAvailable, NotKept, Unwatched, Unreadable }

// What happened with one renderer on this PC. Card is the graphics card with its driver. Told: the player has seen it on home.
// Process and Created name the Sofaro that tried it.
public sealed record RendererRecord(RendererStatus Status, RendererReason Reason = RendererReason.None, string Card = "",
    DateTimeOffset At = default, bool Told = false, bool WasGood = false, int Process = 0, long Created = 0);

public static class Renderers
{
    // What really draws.
    public static RendererChoice Engine(RendererChoice choice) => choice == RendererChoice.Automatic ? RendererChoice.OpenGL : choice;

    // Godot's own name for the driver in use.
    public static RendererChoice Of(string driver) => driver switch
    {
        "vulkan" => RendererChoice.Vulkan,
        "d3d12" => RendererChoice.Direct3D12,
        _ => RendererChoice.OpenGL
    };

    // Always both: a driver without its method leaves the rest to the project file.
    public static string[] Switches(RendererChoice choice) => Engine(choice) switch
    {
        RendererChoice.Vulkan => ["--rendering-method", "forward_plus", "--rendering-driver", "vulkan"],
        RendererChoice.Direct3D12 => ["--rendering-method", "forward_plus", "--rendering-driver", "d3d12"],
        _ => ["--rendering-method", "gl_compatibility", "--rendering-driver", "opengl3"]
    };

    public static string Name(RendererChoice choice) => choice == RendererChoice.Direct3D12 ? "Direct3D 12" : choice.ToString();

    // One plain sentence. Null when there is nothing to say.
    public static string? What(RendererChoice choice, RendererReason reason) => reason switch
    {
        RendererReason.NotStarted => $"{Name(choice)} did not start.",
        RendererReason.NoPicture => $"{Name(choice)} showed no picture.",
        RendererReason.Silent => $"{Name(choice)} stopped responding.",
        RendererReason.Crashed => $"Sofaro crashed with {Name(choice)}.",
        RendererReason.Closing => $"Sofaro could not close with {Name(choice)}.",
        RendererReason.Frozen => $"The last start with {Name(choice)} was cut off.",
        RendererReason.NotAvailable => $"{Name(choice)} could not be used.",
        RendererReason.NotKept => $"The picture of {Name(choice)} was not kept.",
        RendererReason.Unwatched => $"{Name(choice)} could not be started safely.",
        RendererReason.Unreadable => $"It is not known whether {Name(choice)} works here.",
        _ => null
    };

    public static string? OnHome(RendererChoice choice, RendererReason reason, RendererChoice inUse) =>
        What(choice, reason) is { } what ? $"{what} Sofaro now uses {Name(inUse)}." : null;
}

// renderer-state.json in the profile folder. One writer at a time: the Sofaro that starts another one, then that one
// as long as it is healthy, and its watcher only after it has ended.
public sealed class RendererFile
{
    private readonly string path;
    private readonly Action pause;
    private Dictionary<RendererChoice, RendererRecord> records = [];

    // The file is there and says nothing. Then nobody knows whether a start froze the PC.
    public bool Unreadable { get; }

    // Pause is what happens between two tries while another program has the file, for example a virus scanner. Only tests need another one.
    public RendererFile(string folder, Action? pause = null)
    {
        path = Path.Combine(folder, "renderer-state.json");
        this.pause = pause ?? (() => Thread.Sleep(50));
        try
        {
            if (File.Exists(path)) records = Parse(Again(() => File.ReadAllBytes(path)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { Unreadable = true; }
    }

    // Exactly the names, never a number: it would mean another renderer once the list has changed.
    private static Dictionary<RendererChoice, RendererRecord> Parse(byte[] data)
    {
        using (var raw = JsonDocument.Parse(data))
            foreach (var one in raw.RootElement.EnumerateObject())
                if (!Names<RendererChoice>(one.Name) || !Named<RendererStatus>(one.Value, "Status", true) || !Named<RendererReason>(one.Value, "Reason", false)
                    || one.Value.TryGetProperty("Card", out var card) && card.ValueKind != JsonValueKind.String) throw new JsonException("Unknown content");
        return JsonSerializer.Deserialize(data, RendererJson.Default.DictionaryRendererChoiceRendererRecord)!;

        static bool Names<T>(string? name) where T : struct, Enum => Enum.GetNames<T>().Contains(name);
        static bool Named<T>(JsonElement record, string field, bool needed) where T : struct, Enum =>
            record.TryGetProperty(field, out var value) ? value.ValueKind == JsonValueKind.String && Names<T>(value.GetString()) : !needed;
    }

    private T Again<T>(Func<T> work)
    {
        for (int left = 10; ; left--)
        {
            try { return work(); }
            catch (Exception error) when (left > 1 && error is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException)) { pause(); }
        }
    }

    public RendererRecord? this[RendererChoice choice] => records.GetValueOrDefault(choice);
    public IReadOnlyDictionary<RendererChoice, RendererRecord> All => records;

    // Null forgets it. False: it is not on the disk, and then no other renderer may be started.
    public bool Set(RendererChoice choice, RendererRecord? record)
    {
        var next = new Dictionary<RendererChoice, RendererRecord>(records);
        if (record == null) next.Remove(choice);
        else next[choice] = record;
        records = next;
        var temp = $"{path}.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next, RendererJson.Default.DictionaryRendererChoiceRendererRecord);
                stream.Flush(flushToDisk: true); // The next moment may be the one that freezes the PC.
            }
            return Again(() =>
            {
                File.Move(temp, path, overwrite: true);
                return true;
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<RendererChoice, RendererRecord>))]
internal sealed partial class RendererJson : JsonSerializerContext;

// What a start has to do. Start: hand over to this renderer. Ask: it then has to ask "Keep this picture?". Known: it was good here before.
// Failed: a renderer that is known to have failed only now. Twice: another Sofaro is just starting, so this one ends.
public readonly record struct RendererPlan(RendererChoice? Start = null, bool Ask = false, bool Known = false,
    (RendererChoice Choice, RendererReason Reason)? Failed = null, bool Twice = false)
{
    // So long a start can take until its renderer is good or has failed. After that no other Sofaro steps back for it.
    public static readonly TimeSpan Starting = TimeSpan.FromSeconds(60);

    // Try: the player has just picked it, so an old failure does not count. Stay: the command line decides, or another
    // renderer has just failed. Alive: whether the Sofaro of a record still runs.
    public static RendererPlan For(RendererChoice saved, RendererChoice? tried, bool stay, IReadOnlyDictionary<RendererChoice, RendererRecord> records,
        bool unreadable, string card, DateTimeOffset now, Func<RendererRecord, bool> alive)
    {
        var wanted = Renderers.Engine(tried ?? saved);
        foreach (var (choice, record) in records)
        {
            if (record.Status != RendererStatus.Trying) continue;
            if (alive(record)) return new(Twice: !stay && (now - record.At).Duration() < Starting);
            if (tried != choice) return new(Failed: (choice, RendererReason.Frozen));
        }
        if (stay || wanted == RendererChoice.OpenGL) return default;
        var before = records.GetValueOrDefault(wanted);
        if (tried == null)
        {
            if (unreadable) return new(Failed: (wanted, RendererReason.Unreadable));
            // Another card or driver is another chance.
            if (before?.Status == RendererStatus.Failed && before.Card == card) return default;
        }
        // A new driver can draw a broken picture where the old one was good. Only the player sees that.
        bool known = before?.Status == RendererStatus.Good && before.Card == card;
        return new(wanted, Ask: tried != null || !known, known);
    }

    // What comes back when the picture of the tried one is not kept.
    public static RendererChoice Back(RendererChoice saved, RendererChoice tried, IReadOnlyDictionary<RendererChoice, RendererRecord> records) =>
        Renderers.Engine(saved) is var engine && engine != tried && records.GetValueOrDefault(engine)?.Status != RendererStatus.Failed ? engine : RendererChoice.OpenGL;
}

// When a Sofaro may count as good: enough pictures, or frames that drew nothing on purpose because a game is in front.
public static class RendererGood
{
    public const int Pictures = 60;
    public static bool Enough(long drawn, long hidden) => drawn + hidden >= Pictures;

    // What a watched Sofaro still has to write when it closes. Write with an empty record forgets the start. Written: it is on the disk already.
    public static (bool Write, RendererRecord? Record) AtTheEnd(RendererMark mark, bool good, bool answered, bool kept, bool written, string card, DateTimeOffset now)
    {
        var fine = new RendererRecord(RendererStatus.Good, Card: card, At: now);
        if (written || answered && !kept) return default;
        if (kept) return (true, fine);
        // Closed before anybody could say whether it works. That is no failure.
        if (!good) return (true, mark.Known ? fine : null);
        return mark.Ask ? (true, new(RendererStatus.Failed, RendererReason.NotKept, card, now, Told: true)) : default;
    }
}

// Windows lets no program from behind come forward by itself, and without the focus the controller does nothing. Wanted: the Sofaro before
// this one was in front. Only in the first seconds, and never over a game that still runs.
public sealed class FrontWish(long start, bool wanted)
{
    private const int Ms = 5_000, Again = 250;
    private long? asked;

    public bool Now(long now, bool focused, bool browsing)
    {
        wanted &= !focused && browsing && now - start < Ms;
        if (!wanted || now - asked < Again) return false;
        asked = now;
        return true;
    }
}

// This Sofaro ends and another one starts with these arguments. It waits for the buttons, or the next one would get a held one.
// But not for a stick that never rests: nobody may be able to see the picture.
public sealed class RendererLeave(string[] next, long since)
{
    public const int LongestMs = 2_000;
    public string[] Next => next;
    public bool Now(long now, bool released) => released || now - since >= LongestMs;
}

public enum WatchStep { Wait, Leave, End, Replace }

// What the watcher of a Sofaro with Vulkan or Direct3D 12 decides, about once a second. Times are milliseconds of a clock that also
// counts the sleep of the PC. After its first decision it only wants to leave, so nothing is ended or started twice.
public sealed class RendererWatch(long start, bool known)
{
    // A renderer that has never run here, or not with this driver, first builds its shaders.
    public const int KnownMs = 10_000, NewMs = 20_000;
    // Looks without an answer in a row. Behind a game nobody waits for Sofaro, and a game that loads takes everything.
    public const int Unanswered = 5, UnansweredInGame = 30;
    // Busy: Sofaro's own code has the main thread, and that can wait for a drive that has to wake up. A graphics driver hangs in Godot's
    // part of the picture, outside of it. Should it hang inside after all, it only takes longer until OpenGL comes back.
    public const int UnansweredBusy = 60, BusyMs = 60_000;
    // The PC slept, or the watcher itself got no time. What was counted before says nothing, and a PC that wakes up is slow at first.
    public const int GapMs = 2_000, CalmMs = 10_000;
    // Godot's own part of closing, after everything of Sofaro is saved. Before that BusyMs counts.
    public const int ClosingMs = 10_000;

    private long last = start, calm = start, busy, quiet;
    private int missed, missedBusy;
    private bool good, closing, done;

    // Stranger: it is not the process this watcher was given. Code: its exit code once it has ended.
    // Answers: whether its window answered. Null: not asked this time.
    public readonly record struct Seen(bool Stranger = false, int? Code = null, bool Good = false, bool Closing = false, bool? Answers = null,
        bool Shutdown = false, bool Busy = false, bool Game = false);

    public (WatchStep Step, RendererReason Reason) Tick(long now, Seen seen)
    {
        if (done) return (WatchStep.Leave, default);
        var next = Decide(now, seen);
        done = next.Step != WatchStep.Wait;
        return next;
    }

    private (WatchStep Step, RendererReason Reason) Decide(long now, Seen seen)
    {
        if (seen.Stranger) return (WatchStep.Leave, default);
        long passed = now - last;
        last = now;
        if (passed > GapMs)
        {
            missed = missedBusy = 0;
            calm = now + CalmMs;
            passed = 0;
        }
        good |= seen.Good;
        if (seen.Closing && !closing) (closing, busy, quiet, passed) = (true, 0, 0, 0);
        if (seen.Code is { } code)
        {
            // Windows ends everything when it shuts down, and what is closed is closed.
            if (seen.Shutdown || closing) return (WatchStep.Leave, default);
            if (!good) return (WatchStep.Replace, RendererReason.NotStarted);
            return Crash(code) ? (WatchStep.Replace, RendererReason.Crashed) : (WatchStep.Leave, default);
        }
        if (seen.Busy) busy += passed;
        else quiet += passed;
        if (closing) return busy >= BusyMs || quiet >= ClosingMs ? (WatchStep.End, RendererReason.Closing) : default;
        if (!good) return now >= calm && (busy >= BusyMs || quiet >= (known ? KnownMs : NewMs)) ? (WatchStep.Replace, RendererReason.NoPicture) : default;
        if (seen.Answers is not { } answers || now < calm) return default;
        // Two counts: when a long call ends, the next question may still go unanswered for a moment.
        (missed, missedBusy) = answers ? (0, 0) : seen.Busy ? (0, missedBusy + 1) : (missed + 1, missedBusy);
        return missed >= (seen.Game ? UnansweredInGame : Unanswered) || missedBusy >= UnansweredBusy ? (WatchStep.Replace, RendererReason.Silent) : default;
    }

    // An error of Windows itself, or a stop in native code. Not Ctrl+C, not a program that comes too late for a shutdown,
    // and not an error of our own C# code (0xE0434352, 0x8013....).
    public static bool Crash(int code) => unchecked((uint)code) is 0x80000003 or (>= 0xC0000000 and <= 0xCFFFFFFF and not 0xC000013A and not 0xC0000142);
}

// "Keep this picture?" after a change. No program can see a black or broken picture, so no answer means no.
public sealed class KeepPicture
{
    public const int Ms = 15_000;
    private readonly RendererChoice tried, back;
    private long until, last;
    private bool keep; // Going back is selected first: it takes two buttons to keep a picture, and nobody finds them blind.
    private long seconds;

    public bool? Answer { get; private set; }
    public QuickView View { get; private set; } = null!;

    public KeepPicture(RendererChoice tried, RendererChoice back, long now)
    {
        (this.tried, this.back, until, last) = (tried, back, now + Ms, now);
        Tick(now);
    }

    // Shown: the player can answer now. Otherwise the time stands still.
    public void Tick(long now, bool shown = true)
    {
        if (!shown) until += now - last;
        last = now;
        if (Answer != null) return;
        if (now >= until)
        {
            Answer = false;
            return;
        }
        long left = (until - now + 999) / 1000;
        if (left == seconds) return;
        seconds = left;
        Build();
    }

    public void Move(int step)
    {
        if (keep == step > 0) return;
        keep = step > 0;
        Build();
    }

    public void Accept() => Answer ??= keep;
    public void Back() => Answer ??= false;

    private void Build() => View = new(QuickPage.Ask, QuickItem.Resume, "Keep this picture?", $"Sofaro now uses {Renderers.Name(tried)}. Without an answer it goes back in {seconds} s.",
        [new(QuickItem.Cancel, $"Back to {Renderers.Name(back)}"), new(QuickItem.Resume, $"Keep {Renderers.Name(tried)}")], keep ? 1 : 0,
        [(HintKey.Accept, "Choose"), (HintKey.Back, "Go back")]);
}

// The row "Renderer". Unlike every other row it changes nothing before the player has said yes to a restart.
// Problem: why this renderer is not in use. Fixed: the command line of this start decides.
public sealed class RendererRow(RendererChoice inUse, Func<RendererChoice, string?> problem, bool isFixed, Action<RendererChoice> restart)
{
    private static readonly RendererChoice[] All = Enum.GetValues<RendererChoice>();
    private RendererChoice? picked;
    private bool asking;

    // The saved one has failed. Picking it again is a new try.
    private bool Again(Settings settings) => Renderers.Engine(settings.Renderer) is not RendererChoice.OpenGL and var engine && engine != inUse;
    private bool Offers(Settings settings) => !isFixed && ((picked ?? settings.Renderer) != settings.Renderer || Again(settings));

    public void Change(Settings settings, int step)
    {
        if (!asking && !isFixed) picked = All[Math.Clamp((int)(picked ?? settings.Renderer) + step, 0, All.Length - 1)];
    }

    public void Reset()
    {
        if (!asking && !isFixed) picked = RendererChoice.Automatic;
    }

    public Settings Accept(Settings settings)
    {
        if (!Offers(settings)) return settings;
        var target = picked ?? settings.Renderer;
        if (Renderers.Engine(target) != inUse && !asking)
        {
            asking = true;
            return settings;
        }
        bool ask = asking;
        Leave();
        if (ask) restart(target);
        // The others are saved only after "Keep this picture?".
        return !ask || Renderers.Engine(target) == RendererChoice.OpenGL ? settings with { Renderer = target } : settings;
    }

    // The old one stays. False: there was nothing open.
    public bool Leave()
    {
        bool open = asking || picked != null;
        (picked, asking) = (null, false);
        return open;
    }

    public SettingsLine Line(Settings settings)
    {
        var shown = picked ?? settings.Renderer;
        if (asking) return new("Renderer", "Restart Sofaro now?", Renderers.Engine(shown) == RendererChoice.OpenGL ? "Sofaro closes and comes back with OpenGL."
            : $"Sofaro closes and comes back with {Renderers.Name(shown)}. Then it asks whether the picture is good. Without an answer it goes back by itself.");
        var why = isFixed ? "This start was given its renderer by the command line." : Renderers.Engine(shown) == inUse ? null : problem(Renderers.Engine(shown));
        return new("Renderer", Renderers.Name(shown), $"What draws the picture. Automatic takes OpenGL, which works on almost every PC. In use: {Renderers.Name(inUse)}.{(why == null ? "" : " " + why)}",
            Less: !isFixed && shown > 0, More: !isFixed && (int)shown < All.Length - 1);
    }

    public (HintKey, string)[] Hints(Settings settings) => asking ? [(HintKey.Accept, "Restart"), (HintKey.Back, "Not now")]
        : [(HintKey.Change, "Change"), .. Offers(settings) ? [(HintKey.Accept, (picked ?? settings.Renderer) == settings.Renderer ? "Try again" : "Choose")] : Array.Empty<(HintKey, string)>(), (HintKey.Back, "Back"), (HintKey.Section, "Section")];
}

// The command lines. Everything of Sofaro's own renderer choice begins with Prefix and stands behind "--".
public static class RendererArguments
{
    public const string Prefix = "--renderer-";
    private static readonly string[] Pairs = ["--rendering-method", "--rendering-driver"];

    public static string[] Others(string[] user) => [.. user.Where(a => !a.StartsWith(Prefix, StringComparison.Ordinal))];

    public static string? Value(string[] user, string name) => user.FirstOrDefault(a => a.StartsWith(Prefix + name + "=", StringComparison.Ordinal))?[(Prefix.Length + name.Length + 1)..];

    // The player or a test has chosen on the command line. That always wins.
    public static bool Given(string[] all) => Split(all).Engine.Any(a => Pairs.Contains(a));

    // A start of Sofaro after this one: plain, or with a renderer that was only picked and is not saved yet.
    public static string[] Restart(string[] all, RendererChoice? tried = null) =>
        With(all, [], tried is { } choice && Renderers.Engine(choice) != RendererChoice.OpenGL ? [$"{Prefix}try={choice}"] : []);

    // The watcher: without a window, without the graphics driver, and with a log of its own.
    public static string[] Watcher(string[] all, string log) => [.. With(all, ["--headless", "--log-file", log], [], "--log-file").TakeWhile(a => a != "--"), "--"];

    // The Sofaro that is watched. Stand-in: it draws with OpenGL, for tests that end it.
    public static string[] Watched(string[] all, RendererMark mark, string test) =>
        With(all, Renderers.Switches(test == "" ? mark.Choice : RendererChoice.OpenGL), [$"{Prefix}watched={mark}", .. test == "" ? Array.Empty<string>() : [$"{Prefix}test={test}"]]);

    public static RendererChoice? Choice(string? name) => name != null && Enum.GetNames<RendererChoice>().Contains(name) ? Enum.Parse<RendererChoice>(name) : null;

    // What a watcher says about the one it has replaced.
    public static string Failed(RendererChoice choice, RendererReason reason, bool front) => $"{Prefix}failed={choice},{reason}{(front ? ",front" : "")}";
    public static (RendererChoice Choice, RendererReason Reason, bool Front)? Failure(string[] user) =>
        Value(user, "failed")?.Split(',') is [var name, var why, .. var rest] && Choice(name) is { } choice && Enum.TryParse(why, out RendererReason reason) ? (choice, reason, rest is ["front"]) : null;

    // The same start again, without the program itself: what Godot reads, then what is Sofaro's. Drop: pairs of Godot that must not stay.
    public static string[] With(string[] all, string[] engine, string[] own, params string[] drop)
    {
        var (given, user) = Split(all);
        List<string> kept = [];
        for (int i = 0; i < given.Length; i++)
        {
            if (Pairs.Contains(given[i]) || drop.Contains(given[i])) i++;
            else if (given[i] != "--headless") kept.Add(given[i]);
        }
        return [.. kept, .. engine, "--", .. Others(user), .. own];
    }

    private static (string[] Engine, string[] User) Split(string[] all)
    {
        int at = Array.FindIndex(all, a => a is "--" or "++");
        return at < 0 ? (all, []) : (all[..at], all[(at + 1)..]);
    }
}

// What a watched Sofaro hears about itself. Front: the one that handed over was in front.
public sealed record RendererMark(string Run, RendererChoice Choice, bool Ask, bool Known, bool Front)
{
    public override string ToString() => $"{Run},{Choice},{(Ask ? "ask" : "")},{(Known ? "known" : "")},{(Front ? "front" : "")}";

    public static RendererMark? Of(string? text) => text?.Split(',') is [{ Length: > 0 } run, var name, var ask, var known, var front] && RendererArguments.Choice(name) is { } choice
        ? new(run, choice, ask == "ask", known == "known", front == "front") : null;
}
