namespace Sofaro.Application.Saves;

// Which sessions still need a backup. A note on the disk for each game, so a crash forgets none. While somebody else has the note open,
// a virus scanner for example, Windows neither reads nor replaces it. So it is tried for a moment, and what does not get through
// stays in memory: it is due all the same, and written as soon as that works.
internal sealed partial class SaveShelf
{
    private const int DueTries = 12;
    private static readonly TimeSpan DuePause = TimeSpan.FromMilliseconds(50);

    // The end of a game is noted by another thread than the one that stores the last backup. Guards the two below as well.
    private readonly Lock due = new();
    private readonly Dictionary<string, List<PlayedSession>> unwritten = new(StringComparer.Ordinal), ended = new(StringComparer.Ordinal);

    // A note could not be read at the last look, so more can be due than was said.
    internal bool DueHeld { get; private set; }

    private string DueFile(string gameId) => Path.Combine(owed, Path.GetFileName(FolderOf(gameId)) + ".json");

    // With what earlier sessions still owe, also under an old id of the game.
    internal (PlayedSession[] Sessions, bool Written) AddDue(string[] ids, PlayedSession session)
    {
        lock (due)
        {
            if (ended.TryGetValue(ids[0], out var over)) over.Remove(session);
            PlayedSession[] sessions = [.. ids.SelectMany(DueNow).Append(session).Distinct().TakeLast(50)];
            Of(unwritten, ids[0]).AddRange(sessions.Except(Of(unwritten, ids[0])).ToArray());
            return (sessions, Patiently(() => WriteDue(ids[0])));
        }
    }

    // Only these sessions. Another one may have ended meanwhile.
    internal void EndDue(string[] ids, PlayedSession[] sessions)
    {
        lock (due)
            foreach (var id in ids)
            {
                Of(unwritten, id).RemoveAll(sessions.Contains);
                Of(ended, id).AddRange(sessions);
                Patiently(() => WriteDue(id));
            }
    }

    internal void ClearDue(string gameId)
    {
        lock (due)
        {
            unwritten.Remove(gameId);
            ended.Remove(gameId);
            disk.Delete(DueFile(gameId));
        }
    }

    internal DueBackup[] Due()
    {
        lock (due)
        {
            foreach (var id in unwritten.Keys.Union(ended.Keys).ToArray()) Patiently(() => WriteDue(id), 1);
            DueHeld = true; // Until all of them were read. An error below leaves it.
            bool held = false;
            Dictionary<string, DueBackup> all = new(StringComparer.Ordinal);
            if (disk.Find(owed) is { Folder: true })
                foreach (var entry in disk.List(owed).Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    DueBackup? note = null;
                    if (!Patiently(() => note = Note(Path.Combine(owed, entry.Name), SaveJson.Default.DueBackup))) held = true;
                    if (note != null) all[note.GameId] = note;
                }
            DueHeld = held;
            foreach (var id in unwritten.Keys.Union(ended.Keys).ToArray())
                all[id] = new(id, Together(id, all.GetValueOrDefault(id)?.Sessions ?? []));
            return [.. all.Values.Where(one => one.Sessions.Length > 0)];
        }
    }

    private static List<PlayedSession> Of(Dictionary<string, List<PlayedSession>> sessions, string id) =>
        sessions.TryGetValue(id, out var list) ? list : sessions[id] = [];

    // In the order in which they ended. The clock can have gone back in between.
    private PlayedSession[] Together(string id, PlayedSession[] written) => [.. written.Concat(unwritten.GetValueOrDefault(id) ?? []).Distinct()
        .Except(ended.GetValueOrDefault(id) ?? []).TakeLast(50)];

    private PlayedSession[] DueNow(string id)
    {
        PlayedSession[] written = [];
        Patiently(() => written = DueOf(id)?.Sessions ?? []);
        return Together(id, written);
    }

    // What is in the note and what is in memory become one. Throws when the note cannot be read, so nothing in it is ever written over.
    private void WriteDue(string id)
    {
        var written = DueOf(id)?.Sessions ?? [];
        var sessions = Together(id, written);
        if (sessions.Length == 0) disk.Delete(DueFile(id));
        else if (!sessions.SequenceEqual(written)) Write(DueFile(id), new DueBackup(id, sessions), SaveJson.Default.DueBackup);
        unwritten.Remove(id);
        ended.Remove(id);
    }

    private DueBackup? DueOf(string gameId) => Note(DueFile(gameId), SaveJson.Default.DueBackup);

    // This can be the thread that draws the picture, so only for a moment. A full drive does not get better by waiting.
    private static bool Patiently(Action work, int tries = DueTries)
    {
        for (int i = 1; ; i++)
        {
            try
            {
                work();
                return true;
            }
            catch (Exception error) when (SaveDisk.Failed(error))
            {
                if (i == tries || SaveDisk.Full(error)) return false;
                Thread.Sleep(DuePause);
            }
        }
    }
}
