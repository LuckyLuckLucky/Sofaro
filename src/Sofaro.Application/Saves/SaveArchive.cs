using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sofaro.Application.Saves;

// One backup: a ZIP with sofaro-backup.json and the files as "place/path". Any ZIP program can open it.
// The ZIP comment holds the hash of the description, the description the hash of every file.
internal static class SaveArchive
{
    internal const int Format = 1;
    private const string NoteName = "sofaro-backup.json", Seal = "Sofaro save backup, description SHA-256 ";
    private const int NoteLimit = 64 << 20;

    // The file to read stopped the backup, not the place where it is written.
    internal sealed class SourceFailed(SaveFile file, Exception why) : Exception(why.Message, why)
    {
        internal SaveFile File => file;
    }

    internal static string Entry(int place, string path) => FormattableString.Invariant($"{place}/{path}");

    // Writes, reads everything back, and returns the description. The hashes are those of what was really stored.
    internal static SaveNote Write(SaveDisk disk, string target, SaveNote note, IReadOnlyList<SaveFile> files, bool inMotion, CancellationToken stop)
    {
        using (var output = disk.Create(target))
        {
            var stored = new FileNote[files.Count];
            // Leave open: the bytes must reach the disk before the name counts.
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
            {
                for (int i = 0; i < files.Count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    stored[i] = Store(disk, zip, files[i], inMotion, stop);
                }
                note = note with { Files = stored, Fingerprint = Fingerprint(note.Places, stored) };
                var data = JsonSerializer.SerializeToUtf8Bytes(note, SaveJson.Default.SaveNote);
                using (var entry = zip.CreateEntry(NoteName).Open()) entry.Write(data);
                zip.Comment = Seal + Convert.ToHexStringLower(SHA256.HashData(data));
            }
            disk.Flush(output);
        }
        var back = Check(disk, target, stop);
        if (back.Fingerprint != note.Fingerprint || !back.Files.SequenceEqual(note.Files)) throw new InvalidDataException("The backup differs from the saves");
        return back;
    }

    // Stop also counts inside a file: one of 2 GB must not be read and written on beside the next game.
    private static FileNote Store(SaveDisk disk, ZipArchive zip, SaveFile file, bool inMotion, CancellationToken stop)
    {
        Stream source;
        try { source = disk.Read(file.Source, inMotion); }
        catch (Exception error) when (SaveDisk.Failed(error)) { throw new SourceFailed(file, error); }
        using (source)
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var entry = zip.CreateEntry(Entry(file.Place, file.Path), CompressionLevel.Optimal);
            // The ZIP format knows no years outside this range. The exact time is in the description.
            entry.LastWriteTime = file.Modified.Year is > 1980 and < 2107 ? file.Modified : new DateTime(1980, 1, 1);
            using var target = entry.Open();
            var buffer = new byte[1 << 16];
            long length = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                int read;
                try { read = source.Read(buffer); }
                catch (Exception error) when (SaveDisk.Failed(error)) { throw new SourceFailed(file, error); }
                if (read == 0) break;
                hash.AppendData(buffer, 0, read);
                target.Write(buffer, 0, read);
                length += read;
            }
            return new(file.Place, file.Path, length, Convert.ToHexStringLower(hash.GetHashAndReset()), file.Modified, file.ReadOnly, file.Owner);
        }
    }

    // The same content at the same place gives the same fingerprint. Times do not count: emulators rewrite unchanged saves.
    internal static string Fingerprint(PlaceNote[] places, IEnumerable<FileNote> files) => Fingerprint(files.Select(f => (places[f.Place].Key, f.Path, f.Sha256)));

    internal static string Fingerprint(IEnumerable<(string Key, string Path, string Hash)> files)
    {
        var text = string.Concat(files.Select(f => $"{f.Key}\0{f.Path}\0{f.Hash}\n").Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // Reads only the description. It says what is inside, not that it is whole.
    internal static SaveNote Read(SaveDisk disk, string path)
    {
        using var file = disk.Read(path);
        return Guarded(() =>
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
            return Description(zip);
        });
    }

    // Whether every file in it can be read and is what the note says.
    internal static bool Whole(SaveDisk disk, string file, CancellationToken stop)
    {
        try
        {
            Check(disk, file, stop);
            return true;
        }
        catch (Exception error) when (SaveDisk.Failed(error) || error is InvalidDataException) { return false; }
    }

    // Reads every byte. Throws InvalidDataException if anything is missing, damaged or added.
    internal static SaveNote Check(SaveDisk disk, string path, CancellationToken stop)
    {
        using var file = disk.Read(path);
        return Guarded(() =>
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
            var note = Description(zip);
            if (zip.Entries.Count != note.Files.Length + 1) throw new InvalidDataException("The backup holds other files than it says");
            foreach (var row in note.Files)
            {
                Copy(zip, row.Place, row.Path, row.Length, row.Sha256, Stream.Null, stop);
            }
            return note;
        });
    }

    // Writes one file of a backup next to the saves and proves that it arrived.
    internal static void Extract(SaveDisk disk, string archive, string entry, string sha256, string target)
    {
        using (var file = disk.Read(archive))
            Guarded(() =>
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
                var note = Description(zip);
                var row = note.Files.FirstOrDefault(f => Entry(f.Place, f.Path) == entry && f.Sha256 == sha256)
                    ?? throw new InvalidDataException($"{entry} is not in the backup");
                using var output = disk.Create(target);
                Copy(zip, row.Place, row.Path, row.Length, row.Sha256, output);
                disk.Flush(output);
                return true;
            });
        if (disk.Hash(target) != sha256) throw new IOException($"{Path.GetFileName(entry)} was not written correctly");
    }

    private static void Copy(ZipArchive zip, int place, string path, long length, string sha256, Stream target, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var entry = zip.GetEntry(Entry(place, path)) ?? throw new InvalidDataException($"{path} is missing in the backup");
        using var source = entry.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        long left = length;
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            stop.ThrowIfCancellationRequested();
            // A made-up entry could unpack to any size.
            if ((left -= read) < 0) break;
            hash.AppendData(buffer, 0, read);
            target.Write(buffer, 0, read);
        }
        if (left != 0 || Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256) throw new InvalidDataException($"{path} is damaged in the backup");
    }

    private static SaveNote Description(ZipArchive zip)
    {
        var entry = zip.GetEntry(NoteName) ?? throw new InvalidDataException("Not a backup of Sofaro");
        if (entry.Length > NoteLimit) throw new InvalidDataException("The description is too large");
        var data = new byte[entry.Length];
        using (var source = entry.Open()) source.ReadExactly(data);
        if (zip.Comment != Seal + Convert.ToHexStringLower(SHA256.HashData(data))) throw new InvalidDataException("The description is damaged");
        var note = JsonSerializer.Deserialize(data, SaveJson.Default.SaveNote) ?? throw new InvalidDataException("The description is empty");
        if (note.Format != Format) throw new InvalidDataException("The backup belongs to another version of Sofaro");
        // Never trust names. They decide later where something is written.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (note.Places.Any(p => p == null) || note.Places.DistinctBy(p => p.Key).Count() != note.Places.Length || note.Problems.Any(p => p == null) || note.Unclear.Any(u => u == null) || note.Former?.Any(p => p == null) == true || note.Kept?.Any(k => k == null) == true || note.Also?.Any(id => id == null) == true ||
            note.Files.Any(f => f == null || f.Place < 0 || f.Place >= note.Places.Length || f.Length < 0 || !SaveNames.Safe(f.Path) || !names.Add(Entry(f.Place, f.Path))))
            throw new InvalidDataException("The backup holds a file name that is not allowed");
        return note;
    }

    // A damaged ZIP shows itself in many kinds of exceptions. Only a disk that fails stays an IOException of its own.
    private static T Guarded<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is JsonException or NotSupportedException or ArgumentException or FormatException or OverflowException
            or InvalidOperationException or EndOfStreamException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The backup is damaged", error);
        }
    }
}
