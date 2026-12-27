using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

// Archive: the file of the game. Bytes and Files: what comes out of it.
// Problem: everything is as it was. Old: where the files of an earlier archive of this name lie now. They are never deleted, saves can lie among them.
public sealed record UnpackResult(string? Problem, string? Old = null);

public sealed record UnpackPlan(string Archive, string Console, long Size, long Changed, long Bytes, int Files)
{
    internal (string Name, long Length)[] List { get; init; } = [];
}

/// <summary>Unpacks a game for an emulator that cannot open archives, with the tar.exe that Windows brings along. An archive is the file of a stranger: nothing of it may lie outside of its
/// own new folder, links are refused, and nothing in it is ever started. The archive itself is only read. See UnpackedGames for what comes of it.</summary>
/// <remarks>The folder gets its real name only after everything in it was compared with the list. Cut off before that, only the unfinished folder is left, and the next try clears it away. That one is the
/// only thing that is ever deleted here, and only while its mark lies beside it: a finished folder belongs to the player.</remarks>
public sealed partial class GameUnpacker(string? program = null, Func<string, long?>? free = null)
{
    private const long Reserve = 2L << 30, MostBytes = 200L << 30;
    private const int MostFiles = 10_000, LongestList = 2_000_000;
    private readonly string program = program ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
    private readonly Func<string, long?> free = free ?? Room;

    /// <summary>Whether this game waits for that: its emulator is here and opens no archive of this kind.</summary>
    public static bool Waits(EmulationData data, InstalledEmulator[] installed, string? console, string file)
    {
        if (!data.IsArchive(file) || data.System(console) is not { } system || UnpackedGames.File(file) != file) return false;
        var ways = system.Start.Where(start => start.Database == null).Select(start => (Start: start, Emulator: installed.FirstOrDefault(one => one.Info.Name == start.Emulator)))
            .Where(way => way.Emulator != null && (way.Start.Core == null || way.Emulator.Cores.Contains(EmulatedStart.CoreFile(way.Start)))).ToArray();
        return ways.Length > 0 && !ways.Any(way => (way.Start.Archives ?? way.Emulator!.Info.Archives ?? []).Contains(EmulationData.Extension(file)));
    }

    /// <summary>Reads the list of the archive. Both are null when this Windows cannot read such an archive at all: then nothing is offered. With data it is also said before anything is
    /// unpacked that no game of this console is in it.</summary>
    public (UnpackPlan? Plan, string? Problem) Look(string archive, string console, CancellationToken stop, EmulationData? data = null)
    {
        try
        {
            var file = new FileInfo(archive);
            if (!File.Exists(program) || !file.Exists) return default;
            if (GameParts.IsInCloud(file)) return (null, Say.It("The archive lies only in your cloud. Load it to this PC first."));
            var (code, list) = Run(["-tvf", archive], () => { }, stop);
            if (code != 0) return Strange().IsMatch(list) ? (null, Say.It("The archive has names in letters that Windows cannot read here. Unpack it with another program.")) : Locked().IsMatch(list) ? (null, Say.It("The archive has a password, so Sofaro cannot unpack it.")) : Unknown().IsMatch(list) ? default : (null, Say.It("The archive is damaged or not complete."));
            if (list.Length > LongestList / 2) return (null, Say.It("The archive holds too many files for one game.")); // Its beginning can be missing.
            List<(string, long)> all = [];
            foreach (var line in list.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0))
            {
                if (Entry().Match(line) is not { Success: true } entry) return (null, Say.It("Sofaro does not understand the list of this archive."));
                var name = line[0] == 'd' ? entry.Groups[2].Value.TrimEnd('/', '\\') : entry.Groups[2].Value;
                if (line[0] == 'd' && name == ".") continue;
                if (line[0] is not ('-' or 'd') || !IsSafe(name)) return (null, Say.It("The archive holds a link or a path that leads out of its folder. Sofaro does not unpack it."));
                if (line[0] == 'd') continue;
                if (!long.TryParse(entry.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long length)) return (null, Say.It("Sofaro does not understand the list of this archive."));
                all.Add((name.Replace('\\', '/'), length));
            }
            long bytes = 0;
            foreach (var (_, length) in all) if ((bytes += length) is > MostBytes or < 0) return (null, Say.It("What is in the archive is too large."));
            if (all.Count == 0) return (null, Say.It("The archive is empty."));
            if (all.Count > MostFiles) return (null, Say.It("The archive holds too many files for one game."));
            if (data?.System(console) is { } system && !all.Any(one => system.Extensions.Contains(EmulationData.Extension(one.Item1)) || Entrances(data, system).Any(entrance => entrance.Is.IsMatch(one.Item1))))
                return (null, Say.It($"There is no game for {system.Name} in this archive."));
            return (new(archive, console, file.Length, file.LastWriteTimeUtc.Ticks, bytes, all.Count) { List = [.. all] }, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return default; }
    }

    // No drive, no way up, no second stream of a file, and no name that Windows gives to a device.
    internal static bool IsSafe(string name) => name.Length is > 0 and < 230 && name[0] is not ('/' or '\\') && !name.Any(sign => sign < ' ' || sign is ':' or '*' or '?' or '"' or '<' or '>' or '|')
        && name.Split('/', '\\').All(part => part is not (".." or "") && !Device().IsMatch(part) && part[^1] is not (' ' or '.') || part == ".");

    /// <summary>Unpacks it. With a problem nothing is left behind. Busy says why it must not be now. Takes minutes.</summary>
    public UnpackResult Unpack(EmulationData data, UnpackPlan plan, Func<string?> busy, Action<double> progress, CancellationToken stop)
    {
        if (busy() is { } reason) return new(reason);
        if (data.System(plan.Console) is not { } system) return new(Say.It("It did not work. Nothing was changed."));
        var folder = Path.GetDirectoryName(plan.Archive)!;
        var place = UnpackedGames.PlaceOf(plan.Archive);
        var work = place + UnpackedGames.Unfinished;
        FileStream? mark = null;
        try
        {
            if (!Same(plan)) return new(Say.It("The archive has changed meanwhile. Nothing was changed."));
            if (new DirectoryInfo(Path.GetDirectoryName(place)!) is { Exists: true, LinkTarget: not null }) return new(Say.It("The folder for unpacked games is a link. Sofaro leaves it as it is."));
            if (Directory.Exists(place) && !File.Exists(Path.Combine(place, UnpackedGames.Note)) || File.Exists(place)) return new(Say.It($"There is a folder {place} that is not from Sofaro."));
            if (free(folder) is not { } room) return new(Say.It("Sofaro cannot see how much room is free there, so it changes nothing. That is so with folders in the network."));
            if (room < plan.Bytes + Reserve) return new(Say.It($"There is not enough room on the drive. It needs {Math.Ceiling((plan.Bytes + Reserve) / (double)(1L << 30)):0} GB."));
            // The mark lies beside the unfinished folder: it says that the folder is ours, it goes last, and as long as it is held no other Sofaro touches either of them.
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            if (Directory.Exists(work) && !File.Exists(MarkOf(work))) return new(Say.It($"There is a folder {work} that is not from Sofaro."));
            try { mark = new(MarkOf(work), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return new(Say.It("This game is being unpacked already.")); }
            Clear(work);
            Directory.CreateDirectory(work);
            using var enough = CancellationTokenSource.CreateLinkedTokenSource(stop);
            bool grows = false;
            int code;
            string said;
            try
            {
                (code, said) = Run(["-xf", plan.Archive, "-C", work, "--no-same-owner"], () =>
                {
                    long made = SizeOf(work);
                    progress(plan.Bytes == 0 ? 0 : Math.Clamp(made / (double)plan.Bytes, 0, 1));
                    grows |= made > plan.Bytes + (64 << 20); // More comes out than its list says.
                    if (grows || busy() != null) enough.Cancel();
                }, enough.Token);
            }
            catch (OperationCanceledException) when (grows) { throw new InvalidDataException(Say.It("More comes out of the archive than its list says. Nothing was changed.")); }
            stop.ThrowIfCancellationRequested(); // A small one can be finished before anybody has looked.
            if (code != 0) throw new InvalidDataException(Locked().IsMatch(said) ? Say.It("The archive has a password, so Sofaro cannot unpack it.") : Say.It("The archive is damaged or not complete. Nothing was changed."));
            Compare(plan, work);
            if ((Choose(system, work) ?? InFolder(data, system, work)) is not { } game) throw new InvalidDataException(Say.It($"There is no game for {system.Name} in this archive."));
            if (!Same(plan)) throw new InvalidDataException(Say.It("The archive has changed meanwhile. Nothing was changed."));
            if (busy() is { } now) throw new InvalidDataException(now);
            File.WriteAllBytes(Path.Combine(work, UnpackedGames.Note), JsonSerializer.SerializeToUtf8Bytes(new UnpackedGames.Made(UnpackedGames.Current, plan.Size, plan.Changed, Path.GetRelativePath(work, game))));
            string? old = null;
            if (Directory.Exists(place))
            {
                old = Aside(place);
                Directory.Move(place, old);
            }
            try { Directory.Move(work, place); }
            catch (Exception error) when (old != null && error is IOException or UnauthorizedAccessException)
            {
                try { Directory.Move(old!, place); }
                catch (Exception held) when (held is IOException or UnauthorizedAccessException) { throw new InvalidDataException(Say.It($"It did not work. What was unpacked before lies in {old} now, your saves can be among it.")); }
                throw;
            }
            Unmark(ref mark, work);
            return new(null, old);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Trace.TraceWarning($"Unpacking: {error.Message}");
            if (mark != null)
                try
                {
                    Clear(work);
                    Unmark(ref mark, work);
                }
                catch (Exception held) when (held is IOException or UnauthorizedAccessException) { } // Its mark stays, so the next try does it.
            return new(error is OperationCanceledException ? busy() ?? Say.It("It was stopped. Nothing was changed.") : error is InvalidDataException ? error.Message : Say.It("It did not work. Nothing was changed."));
        }
        finally { mark?.Dispose(); }
    }

    private static bool Same(UnpackPlan plan) => new FileInfo(plan.Archive) is { Exists: true } now && now.Length == plan.Size && now.LastWriteTimeUtc.Ticks == plan.Changed;
    private static string MarkOf(string work) => work + ".mark";

    // The unfinished folder, and nothing else. Never through a link.
    private static void Clear(string work)
    {
        if (!Directory.Exists(work)) return;
        if (!work.EndsWith(UnpackedGames.Unfinished, StringComparison.Ordinal) || new DirectoryInfo(work).LinkTarget != null) throw new IOException("It is not from Sofaro.");
        // Windows deletes no file that may only be read. tar.exe writes none like that (tried with .7z, .zip and .tar), but a backup program or the player can have marked one.
        foreach (var file in new DirectoryInfo(work).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            if (file.IsReadOnly) file.IsReadOnly = false;
        Directory.Delete(work, true);
    }

    private static void Unmark(ref FileStream? mark, string work)
    {
        mark?.Dispose();
        mark = null;
        try { File.Delete(MarkOf(work)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Without its folder it says nothing.
    }

    // A name that is still free.
    private static string Aside(string place)
    {
        var name = $"{place}{UnpackedGames.Before}{DateTime.Now:yyyy-MM-dd}";
        for (int i = 2; Path.Exists(name); i++) name = $"{place}{UnpackedGames.Before}{DateTime.Now:yyyy-MM-dd}-{i}";
        return name;
    }

    // The sums inside of the archive were checked by tar. Here every file has to be there with its length, and nothing else. Letters that are not plain can come out of the list in another
    // way, so they are left out of the names.
    private static void Compare(UnpackPlan plan, string work)
    {
        static string Plain(string name) => string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        var all = new DirectoryInfo(work).GetFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false });
        if (all.Any(one => one.LinkTarget != null || one.Attributes.HasFlag(FileAttributes.ReparsePoint))) throw new InvalidDataException(Say.It("The archive holds a link or a path that leads out of its folder. Sofaro does not unpack it."));
        var there = all.OfType<FileInfo>().Where(file => Path.GetRelativePath(work, file.FullName) != UnpackedGames.Note).Select(file => (Plain(Path.GetRelativePath(work, file.FullName)), file.Length)).Order();
        if (!there.SequenceEqual(plan.List.Select(one => (Plain(one.Name), one.Length)).Order())) throw new InvalidDataException(Say.It("Not everything came out of the archive as its list says. Nothing was changed."));
    }

    // A list of discs or tracks before the files it names, then the largest one. A list that names files under other names than they have here opens in no emulator, so the disc
    // itself counts then (seen with a real archive, 2026-12-27).
    private static string? Choose(ConsoleInfo system, string work)
    {
        string[] files = [.. Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Where(file => system.Extensions.Contains(EmulationData.Extension(file)))];
        // And never one that leads out of this folder: it is the list of a stranger.
        bool Inside(string part) => Path.GetFullPath(part).StartsWith(Path.GetFullPath(work) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        files = [.. files.Where(file => !GameParts.IsList(file) || !GameParts.LeadsAway(file) && GameParts.Members(file).All(Inside) && GameParts.Members(file).Any() && GameParts.Members(file).All(part => File.Exists(part) || EmulationData.Extension(part) == "sub"))];
        var parts = GameParts.Belonging(files, _ => { });
        return files.Where(file => !parts.Contains(file)).OrderBy(file => EmulationData.Extension(file) is "m3u" ? 0 : GameParts.IsList(file) ? 1 : 2).ThenByDescending(file => new FileInfo(file).Length)
            .ThenBy(file => file, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    // Where a game that is a folder begins: "code/*.rpx" lies two steps below it. One whose emulator starts folders only out of its own store is not made ready by unpacking.
    private static (Regex Is, int Steps)[] Entrances(EmulationData data, ConsoleInfo system) =>
        system.Start.All(start => data.Emulator(start).InstalledArguments != null) ? []
            : [.. (system.GameFolder ?? []).Select(pattern => (new Regex("(^|/)" + Regex.Escape(pattern).Replace(@"\*", "[^/]*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), pattern.Count(sign => sign == '/') + 1))];

    // The largest one: an update or an addition can lie beside the game and looks like it.
    private static string? InFolder(EmulationData data, ConsoleInfo system, string work)
    {
        var entrances = Entrances(data, system);
        if (entrances.Length == 0) return null;
        HashSet<string> folders = new(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories))
            foreach (var (entrance, steps) in entrances)
                if (entrance.IsMatch(Path.GetRelativePath(work, file).Replace('\\', '/')))
                {
                    var folder = file;
                    for (int i = 0; i < steps; i++) folder = Path.GetDirectoryName(folder)!;
                    folders.Add(folder);
                }
        return folders.Order(StringComparer.OrdinalIgnoreCase).Select(folder => (Game: FolderGame.Read(folder, system.GameFolder!), Size: SizeOf(folder))).Where(one => one.Game != null)
            .OrderByDescending(one => one.Size).Select(one => one.Game!.File).FirstOrDefault();
    }

    private static long SizeOf(string folder)
    {
        // The list of a folder tells the length of a file that is still being written only at its end. Asked one by one, each file tells it at once.
        try { return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => new FileInfo(file.FullName).Length); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static long? Room(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private (int Code, string Said) Run(string[] arguments, Action tick, CancellationToken stop) => GameCompressor.Start(program, arguments, TimeSpan.FromMinutes(2), stop, tick, LongestList);

    // "-rw-r--r--  0 0  0  747418560 Dez 24  1996 Name with spaces.bin": rights, links, two owners, length, three words for the day, name.
    [GeneratedRegex(@"^[a-zA-Z-]\S{9}\S*\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\S+\s+\S+ (.+)$")] private static partial Regex Entry();
    // The tar.exe of Windows 11 (3.8.9) leaves out every file whose name does not fit into the code page of the PC, and says so.
    [GeneratedRegex("unreadable filename|can't be (converted|translated)", RegexOptions.IgnoreCase)] private static partial Regex Strange();
    [GeneratedRegex("passphrase|password|encrypt", RegexOptions.IgnoreCase)] private static partial Regex Locked();
    [GeneratedRegex("Unrecognized archive format|unsupported|not supported", RegexOptions.IgnoreCase)] private static partial Regex Unknown();
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)] private static partial Regex Device();
}
