using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Sofaro.Core;

namespace Sofaro.Storage;

[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(PriorGame))]
internal sealed partial class StorageJson : JsonSerializerContext;

// library.db in the profile folder. It always opens: a file that cannot be used stays untouched or is set aside,
// and the library then lives in memory for this session.
public sealed partial class LibraryFile : ILibraryStore, IPriorFile, IDisposable
{
    private const int ApplicationId = 0x536F6661, Kept = 3; // "Sofa"
    private const int Corrupt = 11, NotADatabase = 26;
    private const string Stamp = "yyyyMMdd-HHmmss-fff", Day = "yyyy-MM-dd";
    private static readonly string[] States = ["ready", "partial", "missing", "offline"], Origins = ["import", "user"];

    private sealed class Refused(string message) : Exception(message);

    private readonly Lock gate = new(); // The screen loads, a worker imports.
    private readonly string folder, path;
    private readonly TimeProvider time;
    private readonly string[] steps;
    private SqliteConnection connection = null!;
    private LibrarySnapshot? loaded;
    private FileStream? owner; // Held as long as this Sofaro may write.

    // One line for home. Null when all is well.
    public string? Message { get; private set; }

    // False when this session's changes are gone after closing.
    public bool Saves { get; private set; } = true;

    // Loads SQLite and its .NET part, which takes about as long as opening the library itself. It touches no file, so it can run on a
    // worker long before anybody knows which profile it is. Trouble shows when the library is opened.
    public static void Warm()
    {
        try
        {
            using var nothing = new SqliteConnection("Data Source=:memory:;Pooling=False");
            nothing.Open();
            using var ask = nothing.CreateCommand();
            ask.CommandText = "SELECT 1";
            ask.ExecuteScalar();
        }
        catch (Exception error) when (error is SqliteException or DllNotFoundException or TypeInitializationException) { }
    }

    public LibraryFile(string folder, TimeProvider clock) : this(folder, clock, LibrarySchema.Steps) { }

    internal LibraryFile(string folder, TimeProvider clock, string[] steps)
    {
        this.folder = folder;
        this.steps = steps;
        time = clock;
        path = Path.Combine(folder, "library.db");
        try
        {
            // Two writers with different libraries in memory would undo each other's changes.
            if (Own() is { } reason)
            {
                Look(reason);
                return;
            }
            // Only what a copy or a recovery of our own can have left behind.
            foreach (var part in Directory.GetFiles(folder, "library.*.part*"))
                if (OwnPart().IsMatch(Path.GetFileName(part))) File.Delete(part);
        }
        catch (Exception error) when (Unavailable(error)) { }
        try
        {
            CheckOwner();
            // The file is gone or empty, but not what the player did: the daily copies still have it.
            if (new FileInfo(path) is not { Exists: true, Length: > 0 } && Copies().Length > 0)
            {
                Recover("gone");
                return;
            }
            try { Start(); }
            catch (Exception error) when (Damaged(error))
            {
                connection?.Dispose();
                Recover("damaged");
            }
        }
        catch (Refused error) { UseMemory(error.Message); }
        catch (Exception error) when (Unavailable(error) || Damaged(error))
        {
            UseMemory("The library cannot be opened. Changes are not saved.");
        }
    }

    private static bool Damaged(Exception error) =>
        error is InvalidDataException or SqliteException { SqliteErrorCode: Corrupt or NotADatabase };

    private static bool Unavailable(Exception error) => error is IOException or UnauthorizedAccessException or SqliteException;

    // The file may be fine, only nobody can use it now: locked, no permission, no room, no memory, a disk that does not answer.
    // A bad sector (23, 1392) and a broken reference stay as they are.
    private static bool OnlyNow(Exception error) => error is not BrokenReference and not IOException { HResult: unchecked((int)0x80070017) or unchecked((int)0x80070570) } &&
        error is IOException or UnauthorizedAccessException or SqliteException { SqliteErrorCode: 3 or 5 or 6 or 7 or 8 or 10 or 13 or 14 or 23 };

    private sealed class BrokenReference(string message) : IOException(message);

    // Opening

    // Exactly the names Sofaro gives itself. A file the player kept under a similar name is never deleted.
    [GeneratedRegex(@"^library\.(restored|(backup|before-lumen)-[0-9]{8}-[0-9]{6}-[0-9]{3}-v[0-9]+\.db)\.part(-journal)?$")]
    private static partial Regex OwnPart();

    [GeneratedRegex(@"^library\.backup-([0-9]{8}-[0-9]{6}-[0-9]{3})-v([0-9]{1,9})\.db$")]
    private static partial Regex OwnCopy();

    // The only one of the troubles with a disk the player can do something about.
    public const string Full = "The drive is full.";
    public static bool IsFull(Exception? error) => error is SqliteException { SqliteErrorCode: 13 } or IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } ||
        error?.InnerException is { } inner && IsFull(inner);

    // Null when this Sofaro may write, otherwise why not. In doubt it only looks: without the lock two of them could write.
    // The system gives the lock back when the other one ends, however it ends.
    private string? Own()
    {
        try
        {
            owner = new(Path.Combine(folder, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return null;
        }
        catch (UnauthorizedAccessException) { return "The library can only be read here. Changes are not saved."; }
        catch (IOException error) when (IsFull(error)) { return "The drive is full. Changes to the library are not saved."; }
        catch (IOException error) when (error is not DirectoryNotFoundException) { return "Another Sofaro is open. Changes are not saved."; }
    }

    // The library as it is now, in memory. Its file is only read.
    private void Look(string reason)
    {
        UseMemory(reason);
        try
        {
            CheckOwner();
            if (!File.Exists(path)) return;
            using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
            other.Open();
            if (Number(other, "PRAGMA user_version") != steps.Length) return;
            other.BackupDatabase(connection);
            loaded = Read(connection);
        }
        catch (Exception error) when (Unavailable(error) || Damaged(error) || error is Refused) { UseMemory(reason); }
    }

    // Says no before SQLite opens the file: opening alone can already change one that is kept in another way.
    // From the file format of SQLite: magic text, user_version at 60, application_id at 68, both big-endian.
    private void CheckOwner()
    {
        const string foreign = "library.db belongs to another program. Changes are not saved.";
        if (!File.Exists(path) || new FileInfo(path).Length == 0) return;
        var head = new byte[100];
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length) return; // Damaged, which opening will tell.
        if (!head.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8)) return;
        long version = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(60)), id = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(68));
        if (id == ApplicationId)
        {
            if (version > steps.Length) throw new Refused("The library belongs to a newer Sofaro. Changes are not saved.");
            return;
        }
        if (id != 0 || version != 0 || File.Exists(path + "-wal")) throw new Refused(foreign);
        // Without any mark: an own file whose first change was cut off has a journal. Otherwise it must be empty.
        if (File.Exists(path + "-journal")) return;
        using var look = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = new Uri(path).AbsoluteUri + "?immutable=1", Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        look.Open();
        if (Number(look, "SELECT count(*) FROM sqlite_master") != 0) throw new Refused(foreign);
    }

    // Without pooling, because a pooled connection keeps the file open after closing.
    private static SqliteConnection Connect(string source)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = source,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 2 // seconds to wait for another program
        }.ToString());
        try
        {
            connection.Open();
            Run(connection, "PRAGMA journal_mode = DELETE; PRAGMA synchronous = FULL;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // Anew: there is no copy to use, so an empty file may become a new library.
    private void Start(bool anew = false)
    {
        connection = Connect(path);
        long id = Number(connection, "PRAGMA application_id"), version = Number(connection, "PRAGMA user_version");
        bool empty = Number(connection, "SELECT count(*) FROM sqlite_master") == 0;
        if (version < 0) throw new InvalidDataException("Impossible version");
        if (empty && version == 0 && id is 0 or ApplicationId)
        {
            if (!anew && Copies().Length > 0) throw new InvalidDataException("Empty, but there are copies");
            Migrate(connection, 0);
        }
        else if (id != ApplicationId) throw new Refused("library.db belongs to another program. Changes are not saved.");
        else if (version > steps.Length) throw new Refused("The library belongs to a newer Sofaro. Changes are not saved.");
        else
        {
            // Before anything is copied or changed: a copy of a damaged library must never count as a copy.
            CheckReferences(connection);
            if (version < steps.Length)
            {
                // Damage is found before the update. What nobody can read afterwards is then the fault of the update.
                CheckValues(connection);
                string? before = null;
                try
                {
                    before = Copy(version);
                    Migrate(connection, (int)version);
                    loaded = Read(connection);
                }
                catch (Exception error) when (Unavailable(error) && !Damaged(error) || error is InvalidDataException && before != null)
                {
                    // As long as the file is as it was, its copy says nothing new, and every start would leave another one.
                    // An error can also come after the new version is saved. Then the copy is all there is from before.
                    try { if (before != null && Number(connection, "PRAGMA user_version") == version) File.Delete(before); }
                    catch (Exception left) when (Unavailable(left)) { }
                    throw new Refused("The library could not be updated. Changes are not saved.");
                }
                Prune(before);
            }
        }
        loaded ??= Read(connection);
    }

    // All steps and the new version in one transaction: the file is either the old one or the new one.
    private void Migrate(SqliteConnection target, int from)
    {
        // A step may have to rebuild a table. This setting has no effect inside a transaction.
        Run(target, "PRAGMA foreign_keys = OFF");
        using (var transaction = target.BeginTransaction())
        {
            for (int i = from; i < steps.Length; i++) Run(target, steps[i], transaction);
            if (BrokenIn(target, transaction) is { } table) throw new BrokenReference($"Broken reference in {table}");
            Run(target, FormattableString.Invariant($"PRAGMA application_id = {ApplicationId}; PRAGMA user_version = {steps.Length};"), transaction);
            // What nobody can read afterwards is never saved. The file then stays as it was.
            if (from > 0) Read(target, transaction);
            transaction.Commit();
        }
        Run(target, "PRAGMA foreign_keys = ON");
    }

    // What: damaged or gone, for the message.
    private void Recover(string what)
    {
        var aside = Path.Combine(folder, $"library.unreadable-{Now()}.db");
        try
        {
            // The journal belongs to the file and may still hold the way back. So both go, or both stay.
            bool moved = File.Exists(path);
            if (moved) File.Move(path, aside);
            try { if (File.Exists(path + "-journal")) File.Move(path + "-journal", aside + "-journal"); }
            catch (Exception error) when (moved && Unavailable(error))
            {
                File.Move(aside, path);
                throw;
            }
        }
        catch (Exception error) when (Unavailable(error))
        {
            throw new Refused("The library is damaged. Changes are not saved.");
        }
        DateTime? from;
        try { from = Restore(); }
        catch (Exception error) when (OnlyNow(error))
        {
            // The copy may be good. Without a new file in its place the next start tries again.
            throw new Refused($"The library was {what}, and its copy cannot be read right now. Changes are not saved.");
        }
        Start(anew: from == null);
        Message = from is { } day
            ? $"The library was {what}. Sofaro uses the copy of {day.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}."
            : $"The library was {what}. It is built again, without your own changes to games.";
    }

    // The newest copy that is whole. Older ones follow if it is not.
    private DateTime? Restore()
    {
        foreach (var copy in Copies().Reverse())
        {
            var part = Path.Combine(folder, "library.restored.part");
            try
            {
                // A copy can be marked as read only. The library itself must not be.
                if (File.Exists(part)) File.SetAttributes(part, FileAttributes.Normal);
                File.Delete(part + "-journal"); // Of another copy. It would be played back into this one.
                File.Copy(copy, part, overwrite: true);
                File.SetAttributes(part, FileAttributes.Normal);
                using (var candidate = Connect(part))
                {
                    // A copy of a newer Sofaro is good, only not for this one. An older copy would lose what it holds.
                    long version = Judge(candidate);
                    if (version > steps.Length) throw new Refused("The copy of the library belongs to a newer Sofaro. Changes are not saved.");
                    // A whole file can still hold a value nobody can read. Then an older copy is the better one.
                    if (version < steps.Length)
                    {
                        // Still a good copy, only this Sofaro cannot bring it up to date. Anything else in its place would push it out.
                        try { Migrate(candidate, (int)version); }
                        catch (Exception error) when (!OnlyNow(error) && (Unavailable(error) || error is InvalidDataException))
                        {
                            throw new Refused("The copy of the library could not be updated. Changes are not saved.");
                        }
                    }
                    Read(candidate);
                }
                File.Move(part, path);
                return StampOf(copy).ToLocalTime();
            }
            // Only a copy that is bad for sure is passed over. An older one would lose what the newest still has.
            catch (Exception error) when (!OnlyNow(error) && (Damaged(error) || Unavailable(error))) { }
        }
        return null;
    }

    private void UseMemory(string message)
    {
        connection?.Dispose();
        Message = message;
        Saves = false;
        connection = Connect(":memory:");
        Migrate(connection, 0);
        loaded = LibrarySnapshot.Empty;
    }

    // Copies

    private string Now() => time.GetUtcNow().ToString(Stamp, CultureInfo.InvariantCulture);

    // More than a day ahead is a clock that was wrong. An hour or two is none: Windows and another system on the same PC can read its
    // clock differently, and the newest copy must not count as old because of that.
    private DateTime Tomorrow => time.GetUtcNow().UtcDateTime.AddDays(1);

    // The oldest first. A date in the future comes from a clock that was wrong, and nobody knows the real one. Such a copy counts as
    // older than all others, or it would push out every new one and come back in its place.
    // Not one of a newer Sofaro: that one always has to stop a recovery (Restore).
    private string[] Copies() =>
        [.. Directory.GetFiles(folder, "library.backup-*.db").Where(file => StampOf(file) != default).OrderBy(file => VersionOf(file) > steps.Length || StampOf(file) <= Tomorrow).ThenBy(file => file, StringComparer.Ordinal)];

    private static DateTime StampOf(string copy) =>
        OwnCopy().Match(Path.GetFileName(copy)) is { Success: true } name && DateTime.TryParseExact(name.Groups[1].Value, Stamp, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : default;

    private static int VersionOf(string copy) => int.Parse(OwnCopy().Match(Path.GetFileName(copy)).Groups[2].Value, CultureInfo.InvariantCulture);

    // At most one a day and only after a change. Called on a worker, for example after an import.
    public void CopyIfDue()
    {
        lock (gate)
        {
            if (!Saves) return;
            try
            {
                // A wrong clock can have dated one in the future.
                var last = OwnCopies().Select(StampOf).Where(at => at <= Tomorrow).LastOrDefault();
                if (time.GetUtcNow().UtcDateTime - last < TimeSpan.FromDays(1) || File.GetLastWriteTimeUtc(path) <= last) return;
                Prune(Copy(steps.Length));
            }
            catch (Exception error) when (Unavailable(error) || Damaged(error))
            {
                Message ??= "The library could not be copied for safety.";
            }
        }
    }

    // A copy under its own name, which the daily copies never push out. Throws an IOException if there is no good one afterwards.
    // The first one stays for good: it is the library before all of this. Of the later ones the newest two are enough.
    public string CopyAside(string reason)
    {
        lock (gate)
        {
            if (!Saves) throw new IOException("The library is not saved in this session");
            string name;
            try { CopyTo(name = Path.Combine(folder, FormattableString.Invariant($"library.{reason}-{After(reason)}-v{steps.Length}.db"))); }
            catch (Exception error) when (Damaged(error) || Unavailable(error)) { throw new IOException(IsFull(error) ? Full : "The library could not be copied.", error); }
            Thin(reason);
            return name;
        }
    }

    // The copies of this reason, the oldest first.
    private (string File, string At)[] Aside(string reason)
    {
        var name = new Regex($"^library\\.{Regex.Escape(reason)}-([0-9]{{8}}-[0-9]{{6}}-[0-9]{{3}})-v([0-9]{{1,9}})\\.db$");
        return [.. Directory.GetFiles(folder, $"library.{reason}-*.db").Select(file => (File: file, Name: name.Match(Path.GetFileName(file))))
            .Where(one => one.Name.Success && int.Parse(one.Name.Groups[2].Value, CultureInfo.InvariantCulture) <= steps.Length)
            .Select(one => (one.File, At: one.Name.Groups[1].Value)).OrderBy(one => one.At, StringComparer.Ordinal)];
    }

    // The time for a new copy, and always later than that of the one before it. So the names are in the order in which the copies were
    // made, whatever the clock said: hours behind after another system, or years when the battery is empty.
    private string After(string reason)
    {
        var now = Now();
        return Aside(reason) is [.., var (_, last)] && string.CompareOrdinal(last, now) >= 0 && DateTime.TryParseExact(last, Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && at.Year < 9999
            ? at.AddMilliseconds(1).ToString(Stamp, CultureInfo.InvariantCulture) : now;
    }

    private void Thin(string reason)
    {
        try
        {
            foreach (var (old, _) in Aside(reason).Skip(1).SkipLast(2)) File.Delete(old);
        }
        catch (Exception error) when (Unavailable(error)) { } // One copy too many does no harm.
    }

    private string Copy(long version)
    {
        var name = Path.Combine(folder, FormattableString.Invariant($"library.backup-{Now()}-v{version}.db"));
        CopyTo(name);
        return name;
    }

    // It counts only after it was read back and judged like a copy that is needed.
    private void CopyTo(string name)
    {
        var part = name + ".part";
        try
        {
            using (var copy = Connect(part))
            {
                connection.BackupDatabase(copy);
                Judge(copy);
                if (!Counts(copy).SequenceEqual(Counts(connection))) throw new IOException("The copy is not complete");
            }
            File.Move(part, name);
        }
        finally { File.Delete(part); }
    }

    // Without those of a newer Sofaro. They are not ours to delete, and they say nothing about our library.
    private IEnumerable<string> OwnCopies() => Copies().Where(copy => VersionOf(copy) <= steps.Length);

    // Only after everything else has worked. The copy that was just made always stays, whatever the clock says.
    private void Prune(string made)
    {
        foreach (var old in OwnCopies().SkipLast(Kept).Where(copy => copy != made))
        {
            try { File.Delete(old); }
            catch (Exception error) when (Unavailable(error)) { } // One copy too many does no harm.
        }
    }

    // The one answer to "is this a whole library?", for a new copy and for one that is needed. Gives its version.
    private long Judge(SqliteConnection target)
    {
        using var check = Command(target, "PRAGMA integrity_check(1)");
        if (check.ExecuteScalar() is not "ok") throw new InvalidDataException("Integrity check failed");
        long version = Number(target, "PRAGMA user_version");
        if (Number(target, "PRAGMA application_id") != ApplicationId || version <= 0) throw new InvalidDataException("Not a library");
        CheckReferences(target);
        // Values nobody can read.
        if (version == steps.Length) Read(target);
        else if (version < steps.Length) CheckValues(target);
        return version;
    }

    private const string NoList = "CASE WHEN {0} IS NULL THEN 0 WHEN instr({0}, char(0)) > 0 OR NOT json_valid({0}) THEN 1 WHEN json_type({0}) NOT IN ('array', 'null') THEN 1 " +
        "ELSE EXISTS (SELECT 1 FROM json_each({0}) WHERE type <> 'text') END", NoDay = "date({0}) IS NOT {0} OR {0} < '0001'";

    // The values of an older library that Read could refuse. Read itself only knows the newest form.
    private static void CheckValues(SqliteConnection target)
    {
        foreach (var (table, column, bad) in new[] { ("game", "added", NoDay), ("installation", "last_seen", NoDay), ("launch_method", "arguments", NoList), ("launch_method", "exclude", NoList),
            ("database_choice", "refused", NoList), ("database_choice", "day", NoDay) })
            if (Number(target, $"SELECT count(*) FROM pragma_table_info('{table}') WHERE name = '{column}'") > 0 &&
                Number(target, $"SELECT count(*) FROM {table} WHERE {string.Format(CultureInfo.InvariantCulture, bad, column)}") > 0)
                throw new InvalidDataException($"Unreadable {column} in {table}");
    }

    private static void CheckReferences(SqliteConnection target)
    {
        if (BrokenIn(target) is { } table) throw new InvalidDataException($"Broken reference in {table}");
    }

    private static string? BrokenIn(SqliteConnection target, SqliteTransaction? transaction = null)
    {
        using var check = Command(target, "PRAGMA foreign_key_check", transaction);
        using var broken = check.ExecuteReader();
        return broken.Read() ? broken.GetString(0) : null;
    }

    private static List<(string Table, long Rows)> Counts(SqliteConnection target)
    {
        List<string> tables = [];
        using (var command = Command(target, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name"))
        using (var row = command.ExecuteReader())
            while (row.Read()) tables.Add(row.GetString(0));
        return [.. tables.Select(table => (table, Number(target, $"SELECT count(*) FROM \"{table}\"")))];
    }

    // Reading

    public LibrarySnapshot Load()
    {
        lock (gate) return loaded ??= Read(connection);
    }

    private static LibrarySnapshot Read(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        T[] All<T>(string columns, string table, Func<SqliteDataReader, T> row)
        {
            using var command = Command(connection, $"SELECT {columns} FROM {table}", transaction);
            using var reader = command.ExecuteReader();
            List<T> rows = [];
            while (reader.Read()) rows.Add(row(reader));
            return [.. rows];
        }
        return new(
            All("id, title, added, genre, user_title, hidden, user_installation", "game", r =>
                new StoredGame(r.GetString(0), r.GetString(1), Date(r, 2), Text(r, 3), Text(r, 4), r.GetBoolean(5), Text(r, 6))),
            All("id, game_id, source, source_key, title, folder, state, last_seen, console, mark, user_console, hidden, stands_for", "installation", r =>
                new StoredInstallation(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                    (InstallState)Array.IndexOf(States, r.GetString(6)), Date(r, 7), Text(r, 8), Text(r, 9), Text(r, 10), r.GetBoolean(11), Text(r, 12))),
            All("installation_id, origin, program, arguments, process_name, exclude, via_launcher", "launch_method", r =>
                new StoredLaunch(r.GetString(0), (LaunchOrigin)Array.IndexOf(Origins, r.GetString(1)),
                    new(r.GetString(2), List(r, 3) ?? [], Text(r, 4), List(r, 5), r.GetBoolean(6)))),
            All("store, store_id, game_id", "store_entry", r => new StoreEntry(r.GetString(0), r.GetString(1), r.GetString(2))),
            All("old_id, game_id", "game_alias", r => new GameAlias(r.GetString(0), r.GetString(1))))
        {
            FileTaken = Number(connection, "SELECT count(*) FROM taken_over WHERE source = 'file'", transaction) > 0,
            Lists = All("list, game_id", "list_entry", r => new ListEntry(r.GetString(0), r.GetString(1))),
            Choices = All("game_id, source, entry, title, asked, refused, day, console", "database_choice", r =>
                new DatabaseChoice(r.GetString(0), r.GetString(1), Text(r, 2), Text(r, 3), r.GetString(4), List(r, 5) ?? [], Date(r, 6)) { Console = Text(r, 7) }),
            Options = All("game_id, name, value", "game_option", r => new StoredOption(r.GetString(0), r.GetString(1), r.GetString(2))),
            // In our order, whoever has written them, or joining by hand could not take one back.
            Apart = [.. All("source, source_key, other_source, other_key", "apart", r => ApartPair.Of((r.GetString(0), r.GetString(1)), (r.GetString(2), r.GetString(3)))).OfType<ApartPair>().Distinct()]
        };

        static string? Text(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);
        static DateOnly Date(SqliteDataReader row, int column) =>
            DateOnly.TryParseExact(row.GetString(column), Day, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
                : throw new InvalidDataException("Unreadable date");
        static string[]? List(SqliteDataReader row, int column)
        {
            if (row.IsDBNull(column)) return null;
            string[]? list;
            try { list = JsonSerializer.Deserialize(row.GetString(column), StorageJson.Default.StringArray); }
            catch (JsonException error) { throw new InvalidDataException("Unreadable list", error); }
            return list?.Contains(null) == true ? throw new InvalidDataException("Unreadable list") : list;
        }
    }

    // Writing

    // Throws an IOException when nothing was saved. The caller keeps its values for this session.
    public void Apply(params LibraryChange[] changes)
    {
        if (changes.All(change => change.IsEmpty)) return;
        lock (gate)
        {
            try
            {
                using var transaction = connection.BeginTransaction();
                foreach (var change in changes) Write(change, transaction);
                transaction.Commit();
                loaded = null;
            }
            // 19: against a rule of the tables. 20: a value of the wrong kind. Trying again changes nothing.
            catch (SqliteException error) when (error.SqliteErrorCode is 19 or 20) { throw new RefusedChange("Could not save the library: a change does not fit", error); }
            catch (SqliteException error) { throw new IOException("Could not save the library", error); }
        }
    }

    public PriorRows LoadPrior()
    {
        lock (gate)
        {
            try
            {
                List<PriorPlay> play = [];
                using (var command = Command(connection, "SELECT prior_id, game_id, seconds, last_played FROM prior_play"))
                using (var row = command.ExecuteReader())
                    while (row.Read())
                        play.Add(new(row.GetString(0), row.GetString(1), row.GetInt64(2),
                            row.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(3))));
                List<ListEntry> lists = [];
                using (var command = Command(connection, "SELECT list, game_id FROM list_entry"))
                using (var row = command.ExecuteReader())
                    while (row.Read()) lists.Add(new(row.GetString(0), row.GetString(1)));
                List<PriorGame> waiting = [];
                using (var command = Command(connection, "SELECT entry FROM prior_waiting"))
                using (var row = command.ExecuteReader())
                    while (row.Read()) waiting.Add(JsonSerializer.Deserialize(row.GetString(0), StorageJson.Default.PriorGame) ?? throw new JsonException());
                List<PriorPair> refused = [];
                using (var command = Command(connection, "SELECT prior_id, game_id FROM prior_refused"))
                using (var row = command.ExecuteReader())
                    while (row.Read()) refused.Add(new(row.GetString(0), row.GetString(1)));
                return new([.. play], [.. lists]) { Waiting = [.. waiting], Refused = [.. refused] };
            }
            catch (Exception error) when (error is SqliteException or ArgumentOutOfRangeException or JsonException)
            {
                throw new IOException("Could not read the play time from before", error);
            }
        }
    }

    public void Apply(LibraryChange change, PriorRows rows)
    {
        if (change.IsEmpty && rows.IsEmpty) return;
        lock (gate)
        {
            if (!Saves) throw new IOException("The library is not saved in this session");
            try
            {
                using var transaction = connection.BeginTransaction();
                Write(change, transaction);
                Each(transaction, rows.Play, """
                    INSERT INTO prior_play (prior_id, game_id, seconds, last_played) VALUES ($0, $1, $2, $3)
                    ON CONFLICT (prior_id) DO UPDATE SET game_id = $1, seconds = $2, last_played = $3
                    """, p => [p.PriorId, p.GameId, p.Seconds, p.LastPlayed?.ToUnixTimeMilliseconds()]);
                Each(transaction, rows.Lists, "INSERT INTO list_entry (list, game_id) VALUES ($0, $1) ON CONFLICT DO NOTHING", l => [l.List, l.GameId]);
                Each(transaction, rows.WaitingGone, "DELETE FROM prior_waiting WHERE prior_id = $0", id => [id]);
                Each(transaction, rows.Waiting, "INSERT INTO prior_waiting (prior_id, entry) VALUES ($0, $1) ON CONFLICT (prior_id) DO UPDATE SET entry = $1",
                    g => [g.Id, JsonSerializer.Serialize(g, StorageJson.Default.PriorGame)]);
                Each(transaction, rows.Refused, "INSERT INTO prior_refused (prior_id, game_id) VALUES ($0, $1) ON CONFLICT DO NOTHING", r => [r.PriorId, r.GameId]);
                transaction.Commit();
                loaded = null;
            }
            catch (SqliteException error) { throw new IOException(IsFull(error) ? Full : "Could not save the library", error); }
        }
    }

    private void Write(LibraryChange change, SqliteTransaction transaction)
    {
        // Games and installations name each other. The references are checked at the end of the transaction.
        Run(connection, "PRAGMA defer_foreign_keys = ON", transaction);
        Each(change.Games, """
            INSERT INTO game (id, title, added, genre, user_title, hidden, user_installation) VALUES ($0, $1, $2, $3, $4, $5, $6)
            ON CONFLICT (id) DO UPDATE SET title = $1, added = $2, genre = $3, user_title = $4, hidden = $5, user_installation = $6
            """, g => [g.Id, g.Title, Date(g.Added), g.Genre, g.UserTitle, g.Hidden, g.UserInstallation]);
        Each(change.AliasesGone, "DELETE FROM game_alias WHERE old_id = $0", id => [id]);
        Each(change.Aliases, """
            INSERT INTO game_alias (old_id, game_id) VALUES ($0, $1) ON CONFLICT (old_id) DO UPDATE SET game_id = $1
            """, a => [a.OldId, a.GameId]);
        Each(change.Entries, """
            INSERT INTO store_entry (store, store_id, game_id) VALUES ($0, $1, $2)
            ON CONFLICT (store, store_id) DO UPDATE SET game_id = $2
            """, e => [e.Store, e.StoreId, e.GameId]);
        // One game can move to the place another one just left. Free all places first.
        Each(change.Installations, "UPDATE installation SET source_key = char(1) || id WHERE id = $0", i => [i.Id]);
        Each(change.Installations, """
            INSERT INTO installation (id, game_id, source, source_key, title, folder, state, last_seen, console, mark, user_console, hidden, stands_for)
            VALUES ($0, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
            ON CONFLICT (id) DO UPDATE SET game_id = $1, source = $2, source_key = $3, title = $4, folder = $5, state = $6,
                last_seen = $7, console = $8, mark = $9, user_console = $10, hidden = $11, stands_for = $12
            """, i => [i.Id, i.GameId, i.Source, i.SourceKey, i.Title, i.Folder, States[(int)i.State], Date(i.LastSeen), i.Console, i.Mark,
                i.UserConsole, i.Hidden, i.StandsFor]);
        Each(change.OwnLaunchesGone ?? [], "DELETE FROM launch_method WHERE installation_id = $0 AND origin = 'user'", id => [id]);
        Each(change.Launches, """
            INSERT INTO launch_method (installation_id, origin, program, arguments, process_name, exclude, via_launcher)
            VALUES ($0, $1, $2, $3, $4, $5, $6)
            ON CONFLICT (installation_id, origin) DO UPDATE SET program = $2, arguments = $3, process_name = $4, exclude = $5, via_launcher = $6
            """, l => [l.InstallationId, Origins[(int)l.Origin], l.Launch.Program, List(l.Launch.Arguments), l.Launch.ProcessName,
                List(l.Launch.Exclude), l.Launch.ViaLauncher]);
        Each(change.ChoicesGone, "DELETE FROM database_choice WHERE game_id = $0 AND source = $1", c => [c.GameId, c.Source]);
        Each(change.Choices, """
            INSERT INTO database_choice (game_id, source, entry, title, asked, refused, day, console) VALUES ($0, $1, $2, $3, $4, $5, $6, $7)
            ON CONFLICT (game_id, source) DO UPDATE SET entry = $2, title = $3, asked = $4, refused = $5, day = $6, console = $7
            """, c => [c.GameId, c.Source, c.Entry, c.Title, c.Asked, List(c.Refused), Date(c.Day), c.Console]);
        Each(change.OptionsGone, "DELETE FROM game_option WHERE game_id = $0 AND name = $1", o => [o.GameId, o.Name]);
        Each(change.Options, "INSERT INTO game_option (game_id, name, value) VALUES ($0, $1, $2) ON CONFLICT (game_id, name) DO UPDATE SET value = $2", o => [o.GameId, o.Name, o.Value]);
        Each(change.ListsGone, "DELETE FROM list_entry WHERE list = $0 AND game_id = $1", l => [l.List, l.GameId]);
        Each(change.Lists, "INSERT INTO list_entry (list, game_id) VALUES ($0, $1) ON CONFLICT DO NOTHING", l => [l.List, l.GameId]);

        Each(change.ApartGone, "DELETE FROM apart WHERE (source = $0 AND source_key = $1 AND other_source = $2 AND other_key = $3) OR (source = $2 AND source_key = $3 AND other_source = $0 AND other_key = $1)", p => [p.Source, p.Key, p.OtherSource, p.OtherKey]);
        Each(change.Apart, "INSERT INTO apart (source, source_key, other_source, other_key) VALUES ($0, $1, $2, $3) ON CONFLICT DO NOTHING", p => [p.Source, p.Key, p.OtherSource, p.OtherKey]);

        if (change.TakesFile) Run(connection, "INSERT INTO taken_over (source) VALUES ('file') ON CONFLICT DO NOTHING", transaction);

        static string Date(DateOnly day) => day.ToString(Day, CultureInfo.InvariantCulture);
        // Read refuses such a list, and a file with one would count as damaged at the next start. So it never gets into the file.
        static string? List(string[]? values) => values == null ? null : values.Contains(null) ? throw new RefusedChange("Could not save the library: a list with an empty place")
            : JsonSerializer.Serialize(values, StorageJson.Default.StringArray);

        void Each<T>(T[] rows, string sql, Func<T, object?[]> values) => this.Each(transaction, rows, sql, values);
    }

    private void Each<T>(SqliteTransaction transaction, T[] rows, string sql, Func<T, object?[]> values)
    {
        if (rows.Length == 0) return;
        using var command = Command(connection, sql, transaction);
        foreach (var row in rows)
        {
            var all = values(row);
            if (command.Parameters.Count == 0)
                for (int i = 0; i < all.Length; i++) command.Parameters.Add(new SqliteParameter($"${i}", null));
            for (int i = 0; i < all.Length; i++) command.Parameters[i].Value = all[i] ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
    }

    private static SqliteCommand Command(SqliteConnection target, string sql, SqliteTransaction? transaction = null)
    {
        var command = target.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private static void Run(SqliteConnection target, string sql, SqliteTransaction? transaction = null)
    {
        using var command = Command(target, sql, transaction);
        command.ExecuteNonQuery();
    }

    private static long Number(SqliteConnection target, string sql, SqliteTransaction? transaction = null)
    {
        using var command = Command(target, sql, transaction);
        return (long)command.ExecuteScalar()!;
    }

    public void Dispose()
    {
        connection.Dispose();
        owner?.Dispose();
    }
}
