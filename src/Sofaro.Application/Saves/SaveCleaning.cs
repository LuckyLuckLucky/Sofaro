namespace Sofaro.Application.Saves;

// Which backups may go. In doubt one stays: one too many costs room, one too few can cost a hundred hours.
internal sealed partial class SaveShelf
{
    // Less than half of it is left. Saves grow and shrink a little all the time.
    internal static bool Shrunk(long now, long before) => now < before / 2;

    // Copies made while playing. They push out only each other, never a backup, and what the player keeps stays. An incomplete one never pushes
    // out a complete one: it can be the only whole copy there is. So both kinds are counted by themselves when there are too many.
    internal const int MostSnapshots = 10;
    internal void CleanSnapshots(string gameId, string part)
    {
        var all = Versions([gameId], part);
        if (all.Any(v => v.Held)) return;
        var copies = all.Where(v => v is { Pinned: false, Note.Kind: BackupKind.Snapshot }).ToArray();
        // The oldest incomplete ones go first. The complete ones have the places that are left, and one at least.
        var whole = copies.Where(v => v.Note!.Complete).ToArray();
        var parts = copies.Where(v => !v.Note!.Complete).ToArray();
        int keepWhole = Math.Max(Math.Min(whole.Length, 1), Math.Min(whole.Length, MostSnapshots - Math.Min(parts.Length, 1)));
        foreach (var version in parts.Skip(Math.Max(1, MostSnapshots - keepWhole)).Concat(whole.Skip(keepWhole)))
        {
            try
            {
                Cleaning?.Invoke(version.File);
                disk.Delete(version.File);
            }
            catch (Exception error) when (SaveDisk.Failed(error)) { }
        }
    }

    // Called only after "made" was stored and checked, so at least that one is good. What the player made or pinned,
    // snapshots, conflicts and files that cannot be read always stay. An incomplete one never pushes out a complete one.
    internal void Clean(string gameId, string part, BackupVersion made, CancellationToken stop)
    {
        var all = Versions([gameId], part);
        // One that is only held right now can be the one that counts.
        if (all.Any(v => v.Held)) return;
        var rules = Rules; // The player can change them at any moment. One clean-up follows one answer.
        var usable = all.Where(v => v.Note is { Kind: not (BackupKind.Snapshot or BackupKind.Conflict) }).ToArray();
        var automatic = usable.Where(v => v is { Pinned: false, Note.Kind: BackupKind.Automatic }).ToArray();
        var doomed = Old([.. automatic.Where(v => !v.Note!.Complete)], rules).ToHashSet();
        if (made.Note!.Complete)
        {
            doomed.UnionWith(Old([.. automatic.Where(v => v.Note!.Complete)], rules));
            doomed.UnionWith(usable.Where(v => v is { Pinned: false, Note.Kind: BackupKind.BeforeRestore }).Skip(rules.Safety).Where(v => Aged(v, usable, rules)));
        }
        if (doomed.Count == 0) return;
        Dictionary<string, bool> whole = new(StringComparer.Ordinal) { [made.File] = true };
        // Asked twice: the last complete backups count, and the last ones of all, which can hold far more.
        Spare([.. usable.Where(v => v.Good)], made.Note, doomed, Whole);
        Spare(usable, made.Note, doomed, Whole);
        foreach (var version in doomed)
        {
            try
            {
                Cleaning?.Invoke(version.File);
                disk.Delete(version.File);
            }
            catch (Exception error) when (SaveDisk.Failed(error)) { }
        }

        bool Whole(BackupVersion version)
        {
            if (!whole.TryGetValue(version.File, out var known)) whole[version.File] = known = SaveArchive.Whole(disk, version.File, stop);
            return known;
        }
    }

    // Both are newest first, by number.
    private IEnumerable<BackupVersion> Old(BackupVersion[] versions, KeepRules rules) => versions.Skip(Math.Max(1, rules.Automatic)).Except(Weekly(versions, rules));

    // Fixed weeks, not "seven days ago": those would move on every day, and nothing would ever get old in them.
    private static long Week(DateTimeOffset time) => time.UtcTicks / (7 * TimeSpan.TicksPerDay);

    // The last one of each of the last weeks that have a backup. A week without one does not count, so neither a long pause nor
    // a clock that runs ahead for a day makes an old save older. A date in the future comes from a clock that was wrong:
    // all of those stay, and they take no week away from the others.
    private IEnumerable<BackupVersion> Weekly(BackupVersion[] versions, KeepRules rules)
    {
        var now = Week(clock.GetUtcNow());
        var weeks = versions.GroupBy(v => Week(v.Note!.Time)).ToArray();
        return weeks.Where(week => week.Key > now).SelectMany(week => week)
            .Concat(weeks.Where(week => week.Key <= now).Where((week, i) => i < rules.Weeks || now - week.Key < rules.Weeks).Select(week => week.First()));
    }

    // The same for the copies before a restore: old by the calendar, and something was stored in as many weeks after it.
    private bool Aged(BackupVersion version, BackupVersion[] all, KeepRules rules) => (clock.GetUtcNow() - version.Note!.Time).TotalDays > rules.SafetyDays &&
        all.Where(v => v.Number > version.Number).Select(v => Week(v.Note!.Time)).Distinct().Count() > rules.SafetyDays / 7;

    private static IEnumerable<(string, string)> Held(SaveNote note) => note.Files.Select(f => note.Places[f.Place].Place).Distinct();

    // Takes out what no newer backup replaces: the last one of every folder, of every file that only older ones have, and the
    // largest one of a file that has shrunk. Newest first.
    private static void Spare(BackupVersion[] versions, SaveNote now, HashSet<BackupVersion> doomed, Func<BackupVersion, bool> whole)
    {
        // After a change of the emulator or a new installation newer backups say nothing about the old place.
        foreach (var chain in versions.Where(v => v.Note!.Kind == BackupKind.Automatic).SelectMany(v => Held(v.Note!).Select(place => (Place: place, Version: v))).GroupBy(x => x.Place, x => x.Version))
            Hold([.. chain]);

        Dictionary<(string, string, string), List<(BackupVersion Version, long Length)>> holders = [];
        foreach (var version in versions)
            foreach (var (id, length) in Files(version.Note!))
                if (holders.TryGetValue(id, out var found)) found.Add((version, length));
                else holders[id] = [(version, length)];
        foreach (var kept in now.Kept ?? [])
            if (holders.TryGetValue(kept.Id, out var found))
            {
                Hold([.. found.Select(h => h.Version)]);
                Larger(found, found[0].Length);
            }
        // Only of files that count today: an autosave that the game threw away itself is none of them.
        foreach (var (id, length) in Files(now))
            if (holders.TryGetValue(id, out var found)) Larger(found, length);

        void Larger(List<(BackupVersion Version, long Length)> found, long length) =>
            Hold([.. found.Where(h => Shrunk(length, h.Length)).OrderByDescending(h => h.Length).Select(h => h.Version)]);

        // The first one that is whole is enough. A damaged one before it stays too: some of its files can still be fine.
        // Reading a whole backup takes time, so that happens only when an older one would go because of it.
        void Hold(BackupVersion[] chain)
        {
            for (int i = 0; i < chain.Length; i++)
            {
                doomed.Remove(chain[i]);
                if (!chain.Skip(i + 1).Any(doomed.Contains) || whole(chain[i])) return;
            }
        }
    }

    private static IEnumerable<((string, string, string) Id, long Length)> Files(SaveNote note) =>
        note.Files.Select(f => (KeptFile.IdOf(note.Places[f.Place].Key, note.Places[f.Place].Folder, f.Path), f.Length));
}
