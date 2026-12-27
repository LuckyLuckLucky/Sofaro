using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sofaro.Core;

/// <summary>One writer per local profile. No command lines or game arguments go into the journal.</summary>
public sealed class SessionFiles : ISessionJournal
{
    private readonly string folder;
    private readonly string primary, fallback;
    private string? current;
    private Guid cachedRun;
    private readonly HashSet<string> logged = [];
    private SessionRow? recorded;
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public SessionFiles(string directory)
    {
        folder = Directory.CreateDirectory(directory).FullName;
        primary = Path.Combine(folder, "open.json");
        fallback = Path.Combine(folder, "open.next.json");
        current = File.Exists(fallback) ? fallback : primary;
    }

    private PlayHistory history = new();
    private bool historyLoaded;
    private string? profile;

    // Whose hours count. Null is the first profile. The log holds those of all.
    public string? Profile
    {
        get => profile;
        set
        {
            if (value == "") value = null;
            if (profile == value) return;
            (profile, history, historyLoaded) = (value, new(), false);
        }
    }

    // For the lists of home.
    public PlayHistory History
    {
        get
        {
            LoadHistory();
            return history;
        }
    }

    // Every session whose hours count, by the same rules as the play time in the details. Reads the log anew, so it belongs on a worker,
    // and there on an object of its own. Throws when a part of it cannot be read: half a sum would look like the whole one.
    public PlaySpan[] Spans() => [.. Rows<SessionRow>("sessions.jsonl", all: true).DistinctBy(row => row.Run).Where(row => row.Profile == profile && !row.Estimated && !WebApps.Is(row.GameId)) // An evening with a film is no play time.
        .Select(row => new PlaySpan(row.GameId, row.Start, row.End, PlayHistory.Length(row.Start, row.End, row.DurationMs)))];

    // The log is read once. After that Complete adds each finished session.
    public PlayTime? Played(params IEnumerable<string> joined) => Played(null, joined);

    public PlayTime? Played(DateTimeOffset? now, IEnumerable<string> joined)
    {
        LoadHistory();
        return history.Of(joined, now);
    }

    // Every game with a session of Sofaro itself.
    public string[] PlayedGames()
    {
        LoadHistory();
        return [.. history.Games];
    }

    private void LoadHistory()
    {
        if (historyLoaded) return;
        foreach (var row in Rows<SessionRow>("sessions.jsonl")) Remember(row);
        historyLoaded = true;
    }

    public bool HasPlayed(string game) => Played([game]) != null;

    private void Remember(SessionRow row)
    {
        if (row.Profile == profile) history.Add(row.Run, row.GameId, row.Start, row.End, row.DurationMs, row.Estimated);
    }

    public bool Locked { get; private set; }

    public OpenSession? Load()
    {
        Locked = false;
        // Only a newer run can occupy the fallback. Never skip or overwrite it while locked.
        current = fallback;
        var newer = Read(fallback);
        if (newer != null) return newer;
        if (Locked)
        {
            current = null;
            return null;
        }
        current = primary;
        var older = Read(primary);
        if (Locked) current = fallback;
        return older;
    }

    private OpenSession? Read(string path)
    {
        try
        {
            var session = JsonSerializer.Deserialize<OpenSession>(File.ReadAllBytes(path), ReadOptions);
            if (session == null || session.Run == Guid.Empty || string.IsNullOrWhiteSpace(session.InstallFolder) ||
                session.Requested > DateTimeOffset.MaxValue.AddMinutes(-1) ||
                (session.Returned != null && session.End == null) ||
                session.Slow?.Any(s => s == null || s.Kept > DateTimeOffset.MaxValue.AddMinutes(-1)) == true ||
                session.Processes.Any(p => p == null || p.Pid <= 0 || p.Created == default) ||
                session.Processes.DistinctBy(p => p.Pid).Count() != session.Processes.Length)
                throw new JsonException("Invalid open session");
            return session;
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A virus scanner or backup holds it. That says nothing about its content.
            Locked = true;
            return null;
        }
        catch (JsonException error)
        {
            var moved = PreserveUnreadable(path);
            Locked = !moved;
            var at = DateTimeOffset.UtcNow;
            Append(Daily(at), new { Event = "unreadable session", At = at, Cause = error.GetType().Name, Moved = moved });
            return null;
        }
    }

    // A sharing violation can prevent even a rename. Retry before touching this path again.
    private bool PreserveUnreadable(string path)
    {
        try
        {
            if (File.Exists(path)) File.Move(path, Path.Combine(folder, $"unreadable-{Guid.NewGuid():N}.json"));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Save(OpenSession session)
    {
        if (current == null) throw new IOException("Session files are locked");
        var temp = current + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, session);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, current, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public void Clear()
    {
        if (current == null) throw new IOException("Session files are locked");
        File.Delete(current);
        Locked = current == fallback;
    }

    // Excel or a backup can lock a log. The row then goes into another file next to it, so nothing waits or gets lost.
    private string[] Targets(string name) =>
        [name, Path.ChangeExtension(name, ".next.jsonl"), Path.ChangeExtension(name, $".{Guid.NewGuid():N}.jsonl")];

    private bool Append(string name, object row)
    {
        foreach (var target in Targets(name))
        {
            try
            {
                using var file = new FileStream(Path.Combine(folder, target), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                var line = JsonSerializer.Serialize(row) + "\n";
                if (file.Length > 0)
                {
                    // An interrupted write can leave half a line. Keep it, but start on a new one.
                    file.Seek(-1, SeekOrigin.End);
                    if (file.ReadByte() != '\n') line = "\n" + line;
                }
                file.Write(Encoding.UTF8.GetBytes(line));
                file.Flush(flushToDisk: true); // open.json is cleared right after the last row
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    private static string Daily(DateTimeOffset at) =>
        "launch-" + at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl";

    // Remember successful writes for this run even if a reader takes an exclusive lock between events.
    private void SelectRun(Guid run)
    {
        if (cachedRun == run) return;
        cachedRun = run;
        logged.Clear();
        recorded = null;
    }

    public void LogOnce(OpenSession session, string name, DateTimeOffset at, string? cause = null, double? returnMs = null)
    {
        SelectRun(session.Run);
        if (logged.Contains(name)) return;
        var day = Daily(at);
        if (Find<EventRow>(day, session.Run, row => row.Run == session.Run && row.Event == name) == null &&
            !Append(day, new EventRow(session.Run, session.GameId, name, at, cause, returnMs,
                session.End?.ExitCode, session.End?.Estimated)))
            throw new IOException("No writable daily log");
        logged.Add(name);
    }

    internal sealed record EventRow(Guid Run, string GameId, string Event, DateTimeOffset At, string? Cause,
        double? ReturnMs, int? ExitCode, bool? Estimated);
    internal sealed record SessionRow(Guid Run, string GameId, DateTimeOffset Start, DateTimeOffset End, int? ExitCode,
        bool Estimated, double DurationMs, DateTimeOffset Usable, double ReturnMs, string? Cause, string? Profile = null);

    // Damaged lines stay in the file and count as missing. So does a file nobody can read right now:
    // a repeated row with the same Run is better than a lost one. All: then it throws instead.
    private T? Find<T>(string name, Guid run, Func<T, bool> wanted) where T : class =>
        Rows<T>(name, run.ToString()).FirstOrDefault(wanted);

    private IEnumerable<T> Rows<T>(string name, string? id = null, bool all = false) where T : class
    {
        foreach (var path in Directory.GetFiles(folder, Path.ChangeExtension(name, null) + ".*jsonl"))
        {
            StreamReader reader;
            try
            {
                // Excel keeps the file open for writing. Reading works only if we allow that.
                reader = new StreamReader(
                    new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            }
            catch (Exception error) when (!all && error is (IOException or UnauthorizedAccessException)) { continue; }
            using (reader)
            {
                while (true)
                {
                    string? line;
                    try { line = reader.ReadLine(); }
                    catch (IOException) when (!all) { break; }
                    if (line == null) break;
                    if (id != null && !line.Contains(id, StringComparison.OrdinalIgnoreCase)) continue;
                    T? row;
                    try { row = JsonSerializer.Deserialize(line, typeof(T), StrictJson.Default) as T; }
                    catch (JsonException) { continue; }
                    if (row != null) yield return row;
                }
            }
        }
    }

    public bool Complete(OpenSession session, DateTimeOffset usable, double returnMs, string? cause)
    {
        // The session row commits the first usable time. After an interruption before Clear only the
        // missing daily event is added, with the recorded values, even on another day.
        SelectRun(session.Run);
        recorded ??= Find<SessionRow>("sessions.jsonl", session.Run, row => row.Run == session.Run);
        if (recorded == null)
        {
            var end = session.End!;
            var start = session.Started ?? session.Requested;
            // Nobody saw the end, for example because the PC was turned off. Up to the last look the game was played for sure.
            var at = end.Estimated && session.Seen > start ? session.Seen.Value : end.At;
            var row = new SessionRow(session.Run, session.GameId, start, at, end.ExitCode, end.Estimated && at == end.At,
                Math.Max(0, (at - start).TotalMilliseconds - session.AwayMs), usable, returnMs, cause, session.Profile);
            if (!Append("sessions.jsonl", row)) return false;
            recorded = row;
        }
        Remember(recorded);
        LogOnce(session, "usable", recorded.Usable, recorded.Cause, recorded.ReturnMs);
        return true;
    }
}
