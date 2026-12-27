using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

public enum CompressStage { Making, Checking, Swapping }

// Problem: the game is as it was. Without one its new files are in their place, and Note has to be told to the library.
// Later: it says nothing about the game, so it can be tried again. Without it the same thing would happen each time.
public sealed record CompressResult(string? Problem, CompressNote? Note = null, bool Later = false);

// A game that lies in new files. Id is for Told, when the library has saved it. Size is that of the file in the library, After that of all new files.
public sealed record CompressNote(string Id, string OldKey, string NewKey, long Size, long Before, long After, string Originals);

/// <summary>Puts a game into a format that needs less room, and nothing of the game is changed or left out. The new file is made under another name, unpacked and
/// compared with the old one byte for byte, and only then takes its place. The old files go into a folder "_originals" beside it until the library has saved where
/// the game lies now. Then they are deleted, as the player wants it since 2026-12-25, but only those that are still exactly what was compared. The list of tracks
/// of a CD is never deleted: it can say more than the new file does. Whatever stops it in between, a note in the profile says what can be finished
/// or thrown away at the next start.</summary>
public sealed partial class GameCompressor(string notes, CompressTools tools, Func<string, string[], CancellationToken, (int Code, string Said)>? run = null, Func<string, long?>? free = null)
{
    private const long Reserve = 2L << 30;
    // Both begin with a sign that the search for games passes over.
    internal const string WorkFolder = "_compressing", OriginalsFolder = "_originals";
    private readonly Func<string, string[], CancellationToken, (int Code, string Said)> run = run ?? Start;
    private readonly Func<string, long?> free = free ?? Room;

    // Before every step that changes something on the disk. Only tests use it, to stop there.
    internal Action<string>? Before { get; init; }

    // Busy says why it must not be now: a game or the emulator runs. Asked at the beginning and right before the files are exchanged.
    public CompressResult Run(CompressPlan plan, Func<string?> busy, Action<CompressStage, double> progress, CancellationToken stop)
    {
        if (busy() is { } reason) return new(reason, Later: true);
        if (tools.For(plan.Kind) is not { } program) return new(Say.It($"{CompressTools.Name(plan.Kind)} is not on this PC."), Later: true);
        // Reading it back needs the room of the whole game once more.
        long needed = plan.Size * (plan.Kind == CompressKind.Wua && !HasLinks(plan.Folder) ? 3 : plan.Kind is CompressKind.Cso or CompressKind.Wua or CompressKind.Zar or CompressKind.Z3ds or CompressKind.ChdCd ? 2 : 1) + Reserve;
        if (free(plan.Folder) is not { } room) return new(Say.It("Sofaro cannot see how much room is free there, so it changes nothing. That is so with folders in the network."), Later: true);
        if (room < needed) return new(Say.It($"There is not enough room on the drive. It needs {needed >> 30} GB for a while."), Later: true);
        // What an earlier try has left can be gone by now: a program that held one of its files has ended.
        foreach (var left in Open().Where(note => !note.Ready && note.OldKey.Equals(plan.OldKey, StringComparison.OrdinalIgnoreCase))) Drop(left);
        if (Open().Any(note => note.OldKey.Equals(plan.OldKey, StringComparison.OrdinalIgnoreCase))) return new(Say.It("An earlier try is not finished yet. Start Sofaro again first."), Later: true);

        // From here until the exchange nobody can write into the files of the game. What was compared is what goes.
        using var held = new Held();
        var stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Old(plan))
            {
                held.Take(file);
                stamps[file] = StampOf(file) ?? throw new InvalidDataException();
            }
            if (!Same(plan, stamps)) throw new InvalidDataException();
        }
        catch (InvalidDataException) { return new(Say.It("The files of the game have changed meanwhile. Nothing was changed."), Later: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Compressing: {error.Message}");
            return new(Say.It("A file of the game is in use. Nothing was changed."), Later: true);
        }

        var id = Guid.NewGuid().ToString("N");
        var work = Path.Combine(plan.Folder, WorkFolder, id);
        var note = new CompressJob(CompressJob.Current, id, false, work, plan.OldKey, plan.NewKey, plan.Size, []);
        try
        {
            Save(note);
            Step("work folder", () => Directory.CreateDirectory(work));
            List<Move> moves = [];
            var aside = Aside(plan);
            long size = 0;
            for (int i = 0; i < plan.Pieces.Length; i++)
            {
                var piece = plan.Pieces[i];
                double from = i / (double)plan.Pieces.Length;
                progress(CompressStage.Making, from);
                var made = Path.Combine(work, Path.GetFileName(piece.Target));
                Step("make", () => Make(program, piece, made, work, stop));
                stop.ThrowIfCancellationRequested();
                progress(CompressStage.Checking, from);
                Step("check", () => Check(program, piece, made, work, stop));
                Step("flush", () => Flush(made));
                size += new FileInfo(made).Length;
                moves.AddRange(piece.Files.Select(file => new Move(file, Path.Combine(aside, Path.GetFileName(file)), null, stamps[file])));
                moves.Add(new(made, piece.Target, new FileInfo(made).Length));
            }
            if (size >= plan.Size) throw new InvalidDataException(Say.It("It would not get smaller. Nothing was changed."));
            if (plan.List != null)
            {
                var list = Path.Combine(work, "list" + Path.GetExtension(plan.List));
                var text = Encoding.Latin1.GetBytes(plan.ListText!);
                Step("list", () => { File.WriteAllBytes(list, text); Flush(list); });
                moves.Add(new(plan.List, Path.Combine(aside, Path.GetFileName(plan.List)), null, stamps[plan.List]));
                moves.Add(new(list, plan.List, text.Length));
            }
            // It took minutes. Nothing may have come in between. Whoever hears of this step can hold it until the library is ready for it.
            progress(CompressStage.Swapping, 1);
            stop.ThrowIfCancellationRequested();
            if (busy() is { } now)
            {
                Drop(note);
                return new(now, Later: true);
            }
            if (!Same(plan, stamps) || plan.Pieces.Any(piece => Path.Exists(piece.Target))) throw new InvalidDataException(Say.It("The files of the game have changed meanwhile. Nothing was changed."));
            // From here on it is finished, at the latest by the next start.
            Save(note = note with { Ready = true, Moves = [.. moves], Originals = aside });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Trace.TraceWarning($"Compressing: {error.Message}");
            Drop(note);
            return new(error is OperationCanceledException ? Say.It("It was stopped. Nothing was changed.") : error is InvalidDataException ? error.Message : Say.It("It did not work. Nothing was changed."), Later: error is OperationCanceledException);
        }
        // Windows moves no folder in which a file is open. What is written from now on is found by its stamp.
        held.Dispose();
        var done = Finish(note);
        if (done != null && !note.Moves.Where(move => move.Length == null).All(move => StampOf(move.To) == move.Stamp))
        {
            Trace.TraceWarning("Compressing: a file of the game was written while it was exchanged.");
            if (Back(note)) return new(Say.It("The files of the game have changed meanwhile. Nothing was changed."), Later: true);
            // Halfway. The note stays, and the next start brings it to an end.
            return new(Say.It("A file of the game is in use. Sofaro goes on with it at its next start."), Later: true);
        }
        return done != null ? new(null, done) : Back(note) ? new(Say.It("A file of the game is in use. Nothing was changed."), Later: true) : new(Say.It("A file of the game is in use. Sofaro goes on with it at its next start."), Later: true);
    }

    // Every file or folder of the game as it is now.
    private static string[] Old(CompressPlan plan) => [.. plan.Pieces.SelectMany(piece => piece.Files), .. plan.List is { } list ? [list] : Array.Empty<string>()];

    // Still what the plan was made from, the text of a list of discs too.
    private static bool Same(CompressPlan plan, Dictionary<string, string> stamps)
    {
        if (plan.Pieces.Sum(piece => piece.Files.Sum(SizeOf)) != plan.Size || stamps.Any(one => StampOf(one.Key) != one.Value)) return false;
        try { return plan.List == null || CompressRules.Named(plan.List, plan.Pieces) == plan.ListText; }
        catch (IOException) { return false; } // It does not name these discs any more.
    }

    // Whether old files of this plan still lie there. The list of tracks always does.
    public static bool Leaves(CompressPlan plan, string originals) => originals != "" && Old(plan).Any(file => !IsTracks(file) && Path.Exists(Path.Combine(originals, Path.GetFileName(file))));

    // Names, CATALOG, ISRC, FLAGS, remarks and further marks inside of a track: the new file does not give all of it back, and nobody compares it.
    private static bool IsTracks(string file) => Path.GetExtension(file).ToLowerInvariant() is ".cue" or ".gdi";

    // At the start of Sofaro, before any game. Every game that lies in new files now and that the library does not know of yet.
    public CompressNote[] Recover()
    {
        List<CompressNote> done = [];
        foreach (var note in Open())
        {
            // Its drive is not there. It is looked at again the next time.
            if (!Directory.Exists(Path.GetDirectoryName(note.OldKey))) continue;
            if (!note.Ready) Drop(note);
            else if (Finish(note) is { } told) done.Add(told);
            else Back(note);
        }
        return [.. done];
    }

    // The library has saved it, so the old files go now. One that is held right now goes at the next start, and until then the note stays. When something of the
    // work is still there, it stays for that alone.
    public void Told(string id)
    {
        try
        {
            if (Open().FirstOrDefault(note => note.Id == id) is { Ready: true } note)
            {
                if (!Retire(note)) return;
                if (Directory.Exists(note.Work))
                {
                    Save(note with { Ready = false, Moves = [] });
                    return;
                }
            }
            File.Delete(Place(id));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Said once more at the next start, and that changes nothing.
    }

    // Deletes the old files, and nothing else: each one by its own name, and only out of the folder that was made for them. When a new file is not there whole, for
    // whatever reason, every old one stays. False: one is still there.
    private bool Retire(CompressJob note)
    {
        // A job of the time when Sofaro promised to keep them. It keeps them.
        if (note.Version < CompressJob.Current || note.Originals is not { } aside) return true;
        if (IsLink(aside)) return true;
        if (!note.Moves.Any(move => move.Length != null) || note.Moves.Any(move => move.Length is { } whole && new FileInfo(move.To) is var made && (!made.Exists || made.Length != whole)))
        {
            Trace.TraceWarning("The new file of a game is not there as it was made, so the old files stay.");
            return true;
        }
        try
        {
            foreach (var (_, old, _, stamp) in note.Moves.Where(move => move.Length == null && !IsTracks(move.To) && Path.Exists(move.To)))
                Step("old file", () =>
                {
                    if (StampOf(old) != stamp)
                    {
                        Trace.TraceWarning("An old file of a game is not what was compared, so it stays.");
                        return;
                    }
                    if (!Directory.Exists(old))
                    {
                        Unlink(old);
                        return;
                    }
                    // As a whole into the work folder first. When the power goes, the rest there is cleared away like all other work, and what somebody puts
                    // into "_originals" meanwhile is never part of it.
                    if (IsLink(Path.GetDirectoryName(note.Work)!) || IsLink(note.Work)) throw new IOException("The work folder has become a link.");
                    Directory.CreateDirectory(note.Work);
                    Directory.Move(old, Path.Combine(note.Work, "old"));
                });
            Clean(note.Work);
            if (Directory.Exists(aside) && !Directory.EnumerateFileSystemEntries(aside).Any()) Directory.Delete(aside, false);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Old files of a game: {error.Message}");
            return false;
        }
    }

    // Goes through the moves in their order. One that is done already is recognised by its files, so it can be called at any point. Null: one was not possible.
    private CompressNote? Finish(CompressJob note)
    {
        try
        {
            // A list of discs has the same place before and after, so only the last move that is done tells how far it came.
            if (IsLink(Path.GetDirectoryName(note.Work)!) || IsLink(note.Work) || note.Originals is { } aside && IsLink(aside)) return null;
            foreach (var (from, to, length, _) in note.Moves[(Array.FindLastIndex(note.Moves, IsDone) + 1)..])
            {
                // Never over a file, and never one that is not whole.
                if (!Path.Exists(from) || Path.Exists(to) || length is { } whole && new FileInfo(from).Length != whole) return null;
                Step("move", () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    if (Directory.Exists(from)) Directory.Move(from, to);
                    else File.Move(from, to, false);
                });
            }
            Clean(note.Work);
            return new(note.Id, note.OldKey, note.NewKey, new FileInfo(note.NewKey).Length, note.Before, note.Moves.Sum(move => move.Length ?? 0), note.Originals ?? "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Exchanging files: {error.Message}");
            return null;
        }
    }

    private static bool IsDone(Move move) => Path.Exists(move.To) && !Path.Exists(move.From);

    // All moves the other way round. True: the game is as it was, and nothing of the try is left.
    private bool Back(CompressJob note)
    {
        try
        {
            if (IsLink(Path.GetDirectoryName(note.Work)!) || IsLink(note.Work) || note.Originals is { } originals && IsLink(originals)) return false;
            foreach (var (from, to, _, _) in note.Moves[..(Array.FindLastIndex(note.Moves, IsDone) + 1)].Reverse())
            {
                Step("back", () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                    if (Directory.Exists(to)) Directory.Move(to, from);
                    else File.Move(to, from, false);
                });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Taking the files back: {error.Message}");
            return false;
        }
        // Only when every original is really there again.
        if (!note.Moves.Where(move => move.Length == null).All(move => Path.Exists(move.From))) return false;
        // Taken back for good: what is left of the work must not be finished at the next start.
        try { Save(note with { Ready = false, Moves = [] }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        Drop(note);
        try { if (note.Originals is { } aside && Directory.Exists(aside) && !IsLink(aside)) Directory.Delete(aside, false); } // Only an empty one.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return true;
    }

    // What was made so far, and then the note about it.
    private void Drop(CompressJob note)
    {
        Clean(note.Work);
        if (!Directory.Exists(note.Work)) Told(note.Id);
    }

    // Only a folder that was made here, and the one around it when nothing else is in it.
    private void Clean(string work)
    {
        if (Path.GetFileName(Path.GetDirectoryName(work)) != WorkFolder || !Guid.TryParseExact(Path.GetFileName(work), "N", out _)) return;
        try
        {
            // Sofaro makes no links there. What lies behind one belongs to somebody else.
            if (IsLink(Path.GetDirectoryName(work)!) || IsLink(work)) return;
            if (Directory.Exists(work))
            {
                Step("read-only", () =>
                {
                    foreach (var file in new DirectoryInfo(work).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(file => file.IsReadOnly).ToArray()) Unlink(file.FullName);
                });
                Step("clean", () => Directory.Delete(work, true));
            }
            if (Path.GetDirectoryName(work) is { } around && Directory.Exists(around) && !Directory.EnumerateFileSystemEntries(around).Any()) Directory.Delete(around, false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Trace.TraceWarning($"Cleaning up: {error.Message}"); }
    }

    // Takes one name of a file away, also of one that is read-only. A second name shares that mark with the file of the player, so the mark is never touched:
    // Windows is told to pass over it. Only for files in a work folder, and for the old files of a game that lies in a new one.
    private static void Unlink(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(file);
            return;
        }
        using var handle = CreateFile(file, 0x00010000 /* DELETE */, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, 0x00200000 /* never through a link */, 0);
        uint how = 0x1 | 0x2 | 0x10; // Delete, at once, also when it is read-only.
        if (handle.IsInvalid || !SetFileInformationByHandle(handle, 21, how, sizeof(uint))) throw new IOException($"A file could not be taken away ({Marshal.GetLastPInvokeError()}).");
    }

    // A folder in which none of the files is yet.
    private static string Aside(CompressPlan plan)
    {
        var files = plan.Pieces.SelectMany(piece => piece.Files).Concat(plan.List is { } list ? [list] : Array.Empty<string>()).Select(file => Path.GetFileName(file)).ToArray();
        for (int i = 1; ; i++)
            if (Path.Combine(plan.Folder, i == 1 ? OriginalsFolder : $"{OriginalsFolder} {i}") is var folder && !files.Any(file => Path.Exists(Path.Combine(folder, file)))) return folder;
    }

    // The programs

    private void Make(string program, CompressPiece piece, string made, string work, CancellationToken stop)
    {
        if (piece.Kind == CompressKind.Zip)
        {
            Zip(piece.Main, made, stop);
            return;
        }
        string[] arguments = piece.Kind switch
        {
            // It would ask its makers for a newer version otherwise.
            CompressKind.Z3ds => ["ctr", "compress", "--no-update-check", "--no-cache", piece.Main, made],
            CompressKind.Zar => [piece.Main, made],
            CompressKind.ChdCd => ["createcd", "-i", piece.Main, "-o", made],
            CompressKind.ChdDvd => ["createdvd", "-i", piece.Main, "-o", made],
            // A user folder of its own: beside a portable Dolphin it would write into that of the player.
            CompressKind.Rvz => ["convert", "-u", Path.Combine(work, "user"), "-i", piece.Main, "-o", made, "-f", "rvz", "-b", "131072", "-c", "zstd", "-l", "5"],
            CompressKind.Cso => ["--block=2048", piece.Main, "-o", made],
            _ => [Stage(piece.Main, work, stop), made]
        };
        Ask(program, arguments, stop);
        if (!File.Exists(made) || new FileInfo(made).Length == 0) throw new IOException("The program made nothing.");
    }

    // Reads the new file back and compares it with the old one. Every way ends with an exception or with a file that holds the same disc.
    private void Check(string program, CompressPiece piece, string made, string work, CancellationToken stop)
    {
        var wrong = new InvalidDataException(Say.It("The new file is not the same as the old one. Nothing was changed."));
        switch (piece.Kind)
        {
            case CompressKind.ChdCd or CompressKind.ChdDvd:
                // It ends with 0 also when the sums do not fit, so only its words count.
                var said = Ask(program, ["verify", "-i", made], stop);
                if (!said.Contains("verification successful", StringComparison.OrdinalIgnoreCase) || said.Contains("error", StringComparison.OrdinalIgnoreCase)) throw wrong;
                // That only says that the new file is whole in itself. A DVD is one piece, so its sum can be compared with that of the image too.
                if (piece.Kind == CompressKind.ChdDvd && (DataSum().Match(Ask(program, ["info", "-i", made], stop)) is not { Success: true } sum || !sum.Groups[1].Value.Equals(Sum(piece.Main, HashAlgorithmName.SHA1, stop), StringComparison.OrdinalIgnoreCase))) throw wrong;
                if (piece.Kind == CompressKind.ChdCd) CompareTracks(program, piece, made, work, stop, wrong);
                break;
            case CompressKind.Rvz:
                string Disc(string file) => Sha1().Match(Ask(program, ["verify", "-u", Path.Combine(work, "user"), "-i", file, "-a", "sha1"], stop)) is { Success: true } match ? match.Value : throw wrong;
                if (!Disc(piece.Main).Equals(Disc(made), StringComparison.OrdinalIgnoreCase)) throw wrong;
                break;
            case CompressKind.Cso:
                var back = Path.Combine(work, "back.iso");
                Ask(program, ["--decompress", made, "-o", back], stop);
                if (!File.Exists(back) || Sum(back, HashAlgorithmName.SHA256, stop) != Sum(piece.Main, HashAlgorithmName.SHA256, stop)) throw wrong;
                File.Delete(back);
                break;
            case CompressKind.Z3ds:
                var whole = Path.Combine(work, "back" + Path.GetExtension(made).Replace(".z", ".", StringComparison.OrdinalIgnoreCase));
                Ask(program, ["ctr", "decompress", "--no-update-check", "--no-cache", made, whole], stop);
                if (!File.Exists(whole) || !SameBytes([piece.Main], [whole], stop)) throw wrong;
                File.Delete(whole);
                break;
            case CompressKind.Zip:
                using (var zip = System.IO.Compression.ZipFile.OpenRead(made))
                using (var old = new FileStream(piece.Main, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                {
                    if (zip.Entries is not [var only] || only.Name != Path.GetFileName(piece.Main) || only.Length != old.Length) throw wrong;
                    using var packed = only.Open();
                    byte[] one = new byte[1 << 16], other = new byte[1 << 16];
                    for (int count; (count = old.ReadAtLeast(one, one.Length, false)) > 0;)
                    {
                        stop.ThrowIfCancellationRequested();
                        if (packed.ReadAtLeast(other.AsSpan(0, count), count, false) != count || !one.AsSpan(0, count).SequenceEqual(other.AsSpan(0, count))) throw wrong;
                    }
                }
                break;
            default:
                var unpacked = Path.Combine(work, "back");
                Directory.CreateDirectory(unpacked);
                Ask(program, [made, unpacked], stop);
                string inside = piece.Kind == CompressKind.Zar ? unpacked : Path.Combine(unpacked, CompressRules.Title(piece.Main) ?? throw wrong);
                string[] Names(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file)).Order(StringComparer.OrdinalIgnoreCase)];
                if (!Directory.Exists(inside) || !Names(inside).SequenceEqual(Names(piece.Main), StringComparer.OrdinalIgnoreCase)) throw wrong;
                foreach (var name in Names(piece.Main))
                    if (Sum(Path.Combine(inside, name), HashAlgorithmName.SHA256, stop) != Sum(Path.Combine(piece.Main, name), HashAlgorithmName.SHA256, stop)) throw wrong;
                break;
        }
    }

    // One entry with the name of the file, as emulators expect it.
    private static void Zip(string from, string to, CancellationToken stop)
    {
        using var file = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create);
        var entry = zip.CreateEntry(Path.GetFileName(from), System.IO.Compression.CompressionLevel.SmallestSize);
        entry.LastWriteTime = File.GetLastWriteTime(from) is { Year: >= 1980 and < 2108 } written ? written : new(1980, 1, 1);
        using var into = entry.Open();
        using var old = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var part = new byte[1 << 16];
        for (int count; (count = old.Read(part)) > 0;)
        {
            stop.ThrowIfCancellationRequested();
            into.Write(part, 0, count);
        }
    }

    // Writes the CD out again and compares every byte of its tracks. Tried with chdman 0.289 and made-up discs: data of 2048, 2336 and 2352 bytes, data with
    // sound, one file for all tracks and one for each, with and without index 0 and pregap, and gdi with and without gaps all come back byte for byte. What is
    // behind the last whole sector of a file is lost, and then this finds a difference and the old game stays. Remarks of the list (CATALOG, ISRC, FLAGS) are not
    // compared, they stay in the old list.
    private void CompareTracks(string program, CompressPiece piece, string made, string work, CancellationToken stop, InvalidDataException wrong)
    {
        var back = Path.Combine(work, "back");
        Directory.CreateDirectory(back);
        bool gdi = piece.Main.EndsWith(".gdi", StringComparison.OrdinalIgnoreCase);
        var list = Path.Combine(back, gdi ? "disc.gdi" : "disc.cue");
        Ask(program, ["extractcd", "-i", made, "-o", list, .. gdi ? Array.Empty<string>() : ["-ob", Path.Combine(back, "disc.bin")]], stop);
        // A gdi has a file for each track, a cue one for all of them, one after the other.
        string[] now = [.. GameParts.Listed(list)];
        if (now.Length == 0 || !now.All(File.Exists) || !SameBytes(piece.Files[1..], now, stop)) throw wrong;
        Directory.Delete(back, true);
    }

    // Several files one after the other, as if they were one.
    private static bool SameBytes(string[] one, string[] other, CancellationToken stop)
    {
        if (one.Sum(file => new FileInfo(file).Length) != other.Sum(file => new FileInfo(file).Length)) return false;
        using var a = new Row(one);
        using var b = new Row(other);
        byte[] first = new byte[1 << 20], second = new byte[1 << 20];
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            int count = a.Read(first);
            if (count != b.Read(second) || !first.AsSpan(0, count).SequenceEqual(second.AsSpan(0, count))) return false;
            if (count == 0) return true;
        }
    }

    private sealed class Row(string[] files) : IDisposable
    {
        private int next;
        private FileStream? open;

        // Always full, except at the very end.
        public int Read(byte[] part)
        {
            int count = 0;
            while (count < part.Length)
            {
                int read = open?.Read(part, count, part.Length - count) ?? 0;
                count += read;
                if (read > 0) continue;
                open?.Dispose();
                open = null;
                if (next == files.Length) break;
                open = new(files[next++], FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            }
            return count;
        }

        public void Dispose() => open?.Dispose();
    }

    // The folder that the archive wants around the game. Its files are second names of the real ones, so nothing is copied or moved for it.
    private static string Stage(string game, string work, CancellationToken stop)
    {
        var stage = Path.Combine(work, "stage");
        var inner = Path.Combine(stage, CompressRules.Title(game) ?? throw new IOException("No title."));
        Directory.CreateDirectory(inner);
        foreach (var folder in Directory.EnumerateDirectories(game, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(inner, Path.GetRelativePath(game, folder)));
        foreach (var file in Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories))
        {
            stop.ThrowIfCancellationRequested();
            var name = Path.Combine(inner, Path.GetRelativePath(game, file));
            if (OperatingSystem.IsWindows() && CreateHardLink(name, file, 0)) continue;
            File.Copy(file, name); // A drive without second names. The room for it is counted.
            File.SetAttributes(name, FileAttributes.Normal);
        }
        return stage;
    }

    private string Ask(string program, string[] arguments, CancellationToken stop)
    {
        var (code, said) = run(program, arguments, stop);
        stop.ThrowIfCancellationRequested();
        return code == 0 ? said : throw new IOException($"{Path.GetFileName(program)} ended with {code}: {said[..Math.Min(400, said.Length)].Trim()}");
    }

    private static (int, string) Start(string program, string[] arguments, CancellationToken stop) => Start(program, arguments, TimeSpan.FromMinutes(5), stop);

    // Below everything else, and gone at once when it is stopped. Each of these programs reads until it is finished, so one that reads nothing for this long hangs.
    // Tick is called while it works. Most: how much of its words is kept, the last ones.
    internal static (int, string) Start(string program, string[] arguments, TimeSpan quiet, CancellationToken stop, Action? tick = null, int most = 64_000)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = tick != null })!;
        using var job = tick == null ? null : new HelperJob(process);
        if (tick != null) process.StandardInput.Close(); // One that asks for a password gets none.
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var said = new StringBuilder();
        // They write their progress again and again. The last words are the ones that count.
        void Hear(object _, DataReceivedEventArgs line) { if (line.Data != null) lock (said) { said.AppendLine(line.Data); if (said.Length > most) said.Remove(0, most / 2); } }
        process.OutputDataReceived += Hear;
        process.ErrorDataReceived += Hear;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        (ulong Bytes, long At) read = (0, Environment.TickCount64);
        while (!process.WaitForExit(200))
        {
            tick?.Invoke();
            if (Reads(process) is var now && now != read.Bytes) read = (now, Environment.TickCount64);
            bool hangs = OperatingSystem.IsWindows() && Environment.TickCount64 - read.At > quiet.TotalMilliseconds;
            if (!hangs && !stop.IsCancellationRequested) continue;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
            stop.ThrowIfCancellationRequested();
            throw new IOException($"{Path.GetFileName(program)} did nothing any more.");
        }
        process.WaitForExit(); // For its last words.
        lock (said) return (process.ExitCode, said.ToString());
    }

    private static ulong Reads(Process process)
    {
        try { return OperatingSystem.IsWindows() && GetProcessIoCounters(process.SafeHandle, out var count) ? count.ReadBytes : 0; }
        catch (InvalidOperationException) { return 0; } // It has just ended.
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct IoCount { public readonly ulong Reads, Writes, Others, ReadBytes, WrittenBytes, OtherBytes; }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetProcessIoCounters(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out IoCount count);

    // Files

    private void Step(string name, Action work)
    {
        Before?.Invoke(name);
        work();
    }

    // The programs do not wait until it is really on the disk.
    private static void Flush(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    private static string Sum(string file, HashAlgorithmName kind, CancellationToken stop)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(kind);
        var part = new byte[1 << 20];
        for (int count; (count = stream.Read(part)) > 0;)
        {
            stop.ThrowIfCancellationRequested();
            hash.AppendData(part, 0, count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static long SizeOf(string path) => Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) : File.Exists(path) ? new FileInfo(path).Length : -1;

    private static bool IsLink(string path) => Path.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    // What tells whether somebody has written into it: the length and the time of every file, for a folder also the names. Null: it is gone, or it is or holds a link.
    private static string? StampOf(string path)
    {
        if (!Path.Exists(path) || IsLink(path)) return null;
        if (!Directory.Exists(path)) return new FileInfo(path) is var file ? $"{file.Length}|{file.LastWriteTimeUtc.Ticks}" : null;
        var all = new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }).ToArray();
        if (all.Any(one => (one.Attributes & FileAttributes.ReparsePoint) != 0)) return null;
        var lines = all.Select(one => Path.GetRelativePath(path, one.FullName) + (one is FileInfo part ? $"|{part.Length}|{part.LastWriteTimeUtc.Ticks}" : "|")).Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    // Open files: everybody may read them, nobody may write.
    private sealed class Held : IDisposable
    {
        private readonly List<Microsoft.Win32.SafeHandles.SafeFileHandle> all = [];

        public void Take(string path)
        {
            foreach (var file in Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }) : [path])
                all.Add(File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        }

        public void Dispose()
        {
            foreach (var one in all) one.Dispose();
            all.Clear();
        }
    }

    private static bool HasLinks(string folder)
    {
        try { return !OperatingSystem.IsWindows() || new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).DriveFormat == "NTFS"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static long? Room(string folder)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root && !root.StartsWith(@"\\") ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // Notes

    private string Place(string id) => Path.Combine(notes, id + ".json");

    private void Save(CompressJob note) => Step("note", () =>
    {
        // It would not be believed later, and then nobody could finish the work.
        if (!note.Fits) throw new IOException("The files of the game lie in another way than a note can say.");
        Directory.CreateDirectory(notes);
        var part = Place(note.Id) + ".part";
        using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(JsonSerializer.SerializeToUtf8Bytes(note, CompressJson.Default.CompressJob));
            file.Flush(flushToDisk: true);
        }
        File.Move(part, Place(note.Id), true);
    });

    // One that cannot be read is left alone: it says nothing, and nothing is deleted because of it.
    private CompressJob[] Open()
    {
        List<CompressJob> all = [];
        try
        {
            if (Directory.Exists(notes))
                foreach (var file in Directory.GetFiles(notes, "*.json"))
                    try { if (JsonSerializer.Deserialize(File.ReadAllBytes(file), CompressJson.Default.CompressJob) is { } note && Path.GetFileNameWithoutExtension(file) == note.Id)
                        {
                            if (note.Fits) all.Add(note);
                            else Trace.TraceWarning("A note about a compressed game names files that cannot belong to it. Nothing is moved or deleted because of it.");
                        }
                    }
                    catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { Trace.TraceWarning($"A note about a compressed game: {error.Message}"); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return [.. all];
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{40}\b")] private static partial Regex Sha1();
    [GeneratedRegex(@"Data SHA1:\s*([0-9a-fA-F]{40})")] private static partial Regex DataSum();
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLink(string name, string existing, nint security);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, int kind, in uint what, int length);
}

// Length only for a new file: how long it has to be. Stamp only for an old one: what it was when it was compared.
internal sealed record Move(string From, string To, long? Length, string? Stamp = null);

// Ready: everything is made and checked, only the files have to be exchanged. Before that all of it can be thrown away.
internal sealed partial record CompressJob(int Version, string Id, bool Ready, string Work, string OldKey, string NewKey, long Before, Move[] Moves, string? Originals = null)
{
    // 1: the old files were promised to stay, or nobody knows whether they are still the same.
    public const int Current = 2;

    // Nothing in a note is believed: it says what is moved and deleted. All of it has to lie where Run puts it, beside the game, by its name alone.
    [JsonIgnore]
    public bool Fits
    {
        get
        {
            if (Moves.Any(move => move == null) || Version is < 1 or > Current || !Guid.TryParseExact(Id, "N", out _) || !Plain(OldKey) || !Plain(NewKey) || Path.GetDirectoryName(OldKey) is not { } folder || !In(folder, NewKey)
                || !Is(Work, Path.Combine(folder, GameCompressor.WorkFolder, Id))) return false;
            if (Originals != null && (!Plain(Originals) || !In(folder, Originals) || !Ours().IsMatch(Path.GetFileName(Originals)))) return false;
            if (!Ready) return Moves.Length == 0;
            if (Originals == null || !Moves.All(move => Plain(move.From) && Plain(move.To) && (move.Length == null
                ? In(folder, move.From) && Is(move.To, Path.Combine(Originals, Path.GetFileName(move.From))) && !Hidden(move.From) && (Version < Current || move.Stamp != null)
                : In(Work, move.From) && In(folder, move.To) && !Hidden(move.To)))) return false;
            return Moves.Any(move => move.Length == null && Is(move.From, OldKey)) && Moves.Any(move => move.Length != null && Is(move.To, NewKey));
        }
    }

    private static bool Plain(string path) => !path.Contains('\0') && Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path && Path.GetFileName(path).Length > 0;
    private static bool Is(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
    private static bool In(string folder, string path) => Path.GetDirectoryName(path) is { } around && Is(around, folder);
    private static bool Hidden(string path) => Path.GetFileName(path) is var name && (Is(name, GameCompressor.WorkFolder) || Ours().IsMatch(name));
    [GeneratedRegex("^_originals( [0-9]{1,6})?$")] private static partial Regex Ours();
}

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, WriteIndented = true)]
[JsonSerializable(typeof(CompressJob))]
internal sealed partial class CompressJson : JsonSerializerContext;
