using System.Security.Cryptography;

namespace Sofaro.Application.Saves;

public readonly record struct DiskEntry(string Name, bool Folder, bool Link, long Length, DateTime Modified, bool ReadOnly);

// Every touch of the disk goes through here, so a test can break any single one of them.
// Real gives the folder behind junctions and links. Windows needs its own answer for that.
public class SaveDisk(Func<string, string>? real = null)
{
    public virtual string Real(string folder) => (real ?? Path.GetFullPath)(folder);

    // Null when nothing is there. Everything else that goes wrong is an exception, never "nothing there".
    public virtual DiskEntry? Find(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return Entry((attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // The whole drive is not there, so nobody knows what lies in the folder.
    public virtual bool Away(string folder)
    {
        try { return Path.GetPathRoot(folder) is { Length: > 0 } drive && Find(drive) == null; }
        catch (IOException) { return true; } // An empty slot, or another PC that does not answer.
    }

    public virtual DiskEntry[] List(string folder) => [.. new DirectoryInfo(folder)
        .EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).Select(Entry)];

    // Cloud folders mark their files as reparse points too. Only something that leads elsewhere is a link.
    private static DiskEntry Entry(FileSystemInfo info) => new(info.Name, info is DirectoryInfo,
        (info.Attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget != null,
        info is FileInfo file ? file.Length : 0, info.LastWriteTimeUtc, (info.Attributes & FileAttributes.ReadOnly) != 0);

    // Fails while another program has the file open for writing, unless the caller accepts a file in motion.
    public virtual Stream Read(string path, bool inMotion = false) => new FileStream(path, FileMode.Open, FileAccess.Read,
        inMotion ? FileShare.ReadWrite | FileShare.Delete : FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    // Never replaces a file.
    public virtual Stream Create(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16);

    public virtual void Flush(Stream file)
    {
        if (file is FileStream stream) stream.Flush(flushToDisk: true);
        else file.Flush();
    }

    // Never replaces a file.
    public virtual void Move(string from, string to) => File.Move(from, to, overwrite: false);

    // Only for Sofaro's own small state files.
    public virtual void Replace(string from, string to) => File.Move(from, to, overwrite: true);

    public virtual void Mark(string path, DateTime modified, bool readOnly)
    {
        File.SetLastWriteTimeUtc(path, modified);
        if (readOnly) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
    }

    public virtual void Delete(string path)
    {
        if (!File.Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    // Only an empty one.
    public virtual void DeleteFolder(string path) => Directory.Delete(path, recursive: false);

    public virtual void MakeFolder(string path) => Directory.CreateDirectory(path);

    // Null when the drive does not say.
    public virtual long? Free(string folder)
    {
        try { return Path.GetPathRoot(folder) is { Length: > 0 } root && !root.StartsWith(@"\\", StringComparison.Ordinal) ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // Held by this and every other Sofaro on the same folder. Null when somebody else has it.
    public virtual IDisposable? Lock(string path)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) when (error is not (DirectoryNotFoundException or FileNotFoundException)) { return null; }
    }

    // Built from the steps above, so a broken step breaks these too.

    public static bool Failed(Exception error) => error is IOException or UnauthorizedAccessException;

    public static bool Full(Exception error) => error is IOException && (error.HResult & 0xFFFF) is 39 or 112;

    // A folder that does not exist yet has no real path, but the one above it has. So it stays the same once it is made.
    public string RealOf(string folder)
    {
        try
        {
            for (var at = folder; at != null; at = Path.GetDirectoryName(at))
                if (Find(at) != null) return Path.GetFullPath(Path.Combine(Real(at), Path.GetRelativePath(at, folder)));
        }
        catch (Exception error) when (Failed(error)) { } // Whoever reads the folder meets the same error and says it.
        return folder;
    }


    public bool HoldsAnything(string folder) => Find(folder) is { Folder: true } && List(folder).Length > 0;

    public bool Has(string path) => Find(path) is { Folder: false };

    public string Hash(string path, bool inMotion = false, CancellationToken stop = default)
    {
        using var file = Read(path, inMotion);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        int read;
        while ((read = file.Read(buffer)) > 0)
        {
            stop.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public void Write(string path, ReadOnlySpan<byte> data)
    {
        var part = path + ".part";
        Delete(part);
        using (var file = Create(part))
        {
            file.Write(data);
            Flush(file);
        }
        Replace(part, path);
    }

    public byte[]? Bytes(string path, long limit)
    {
        if (Find(path) is not { Folder: false } entry) return null;
        if (entry.Length > limit) throw new InvalidDataException($"{entry.Name} is too large");
        using var file = Read(path);
        var data = new byte[entry.Length];
        file.ReadExactly(data);
        return data;
    }
}
