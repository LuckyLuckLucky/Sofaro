using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Emulation;

// Where an emulator comes from: only from its makers. Repository: its releases on GitHub, File says which one is for this PC. Marker: a file, or with "/" a
// folder, that makes it keep everything beside its program. Licences and sources looked up in December 2026.
internal sealed record EmulatorSource(string Name, string Licence, string? Repository = null, string? File = null, string? Marker = null);

/// <summary>Gets an emulator that is missing, after the player has seen what comes from where and said yes. After Lumen 1.5 (EmuInstaller.cs). It goes into a
/// folder of Sofaro's own, whole or not at all, and never over anything that is there. Nothing of it is started here. DuckStation and Ryujinx are not in the
/// list: the first wants to be loaded from its own page, the second has no makers any more. Never a BIOS file, a firmware or a key.</summary>
public sealed partial class EmulatorDownload(HttpClient http, string folder, Func<string, string, CancellationToken, string?>? unpack7z = null)
{
    private const long LargestCore = 200L << 20, Largest = 1L << 30, Unpacked = 4L << 30, Reserve = 1L << 30;
    private const int MostFiles = 50_000, Redirects = 4;
    private static readonly string[] Hosts = ["api.github.com", "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com", "dl.dolphin-emu.org", "buildbot.libretro.com"];

    internal static readonly EmulatorSource[] All =
    [
        new("RetroArch", "GPL-3.0"),
        new("Dolphin", "GPL-2.0", Marker: "portable.txt"),
        new("Cemu", "MPL-2.0", "cemu-project/Cemu", @"^cemu-[\d.]+-windows-x64\.zip$", "portable/"),
        new("Azahar", "GPL-2.0", "azahar-emu/azahar", @"^azahar-windows-msvc-[\d.]+\.zip$", "user/"),
        new("PCSX2", "GPL-3.0", "PCSX2/pcsx2", @"^pcsx2-v[\d.]+-windows-x64-Qt\.7z$", "portable.txt"),
        new("RPCS3", "GPL-2.0", "RPCS3/rpcs3-binaries-win", @"^rpcs3-.*_win64_msvc\.7z$", "portable/"),
        new("shadPS4", "GPL-2.0", "shadps4-emu/shadPS4", @"^shadps4-win64-sdl-[\d.]+\.zip$", "user/"),
        new("PPSSPP", "GPL-2.0", "hrydgard/ppsspp", @"^PPSSPP-v[\d.]+-Windows-x64\.zip$", "memstick/"),
        new("Vita3K", "GPL-2.0", "Vita3K/Vita3K", @"^windows-latest\.zip$", "portable/"),
        new("xemu", "GPL-2.0", "xemu-project/xemu", @"^xemu-[\d.]+-windows-x86_64\.zip$", "xemu.toml"),
        new("Xenia Canary", "BSD-3-Clause", "xenia-canary/xenia-canary-releases", @"^xenia_canary_windows.*\.zip$", "portable.txt"),
        new("Flycast", "GPL-2.0", "flyinghead/flycast", @"^flycast-win64-[\d.]+\.zip$"),
        new("mGBA", "MPL-2.0", "mgba-emu/mgba", @"^mGBA-[\d.]+-win64\.7z$", "portable.ini"),
        new("melonDS", "GPL-3.0", "melonDS-emu/melonDS", @"^melonDS-[\d.]+-windows-x86_64\.zip$", "portable.txt")
    ];

    // So long nobody has to say anything while a file comes.
    internal TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(30);

    // The folder whose sub folders are the emulators that were loaded here.
    public string Place => folder;

    public static bool Offers(string emulator) => All.Any(one => one.Name == emulator);

    // What would come. Throws InvalidDataException with a sentence for the player.
    public async Task<EmulatorOffer> Ask(string emulator, CancellationToken stop)
    {
        var source = All.First(one => one.Name == emulator);
        if (source.Repository != null) return await OfGitHub(source, stop).ConfigureAwait(false);
        if (emulator == "Dolphin")
        {
            // Its releases are named after their month, and some months have none.
            var page = await Text("https://dl.dolphin-emu.org/releases/", stop, quiet: true).ConfigureAwait(false);
            var months = page == null ? [] : Month().Matches(page).Select(one => one.Groups[1].Value).Distinct().OrderDescending().ToArray();
            if (months.Length == 0) months = [.. Enumerable.Range(0, 12).Select(back => DateTime.UtcNow.AddMonths(-back).ToString("yyMM"))];
            foreach (var month in months.Take(12))
                foreach (var version in new[] { month + "a", month }) // A second one in the same month has a letter.
                    if (await Head($"https://dl.dolphin-emu.org/releases/{version}/dolphin-{version}-x64.7z", stop).ConfigureAwait(false) is { Size: var size })
                        return new(emulator, version, $"dolphin-{version}-x64.7z", size, source.Licence, new($"https://dl.dolphin-emu.org/releases/{version}/dolphin-{version}-x64.7z"), null);
        }
        else if (await Text("https://buildbot.libretro.com/stable/", stop).ConfigureAwait(false) is { } list
            && Stable().Matches(list).Select(one => Version.Parse(one.Groups[1].Value)).OrderDescending().FirstOrDefault() is { } version)
        {
            var address = $"https://buildbot.libretro.com/stable/{version}/windows/x86_64/RetroArch.7z";
            if (await Head(address, stop).ConfigureAwait(false) is { Size: var size }) return new(emulator, version.ToString(), "RetroArch.7z", size, source.Licence, new(address), null);
        }
        throw new InvalidDataException(Say.It($"The makers of {emulator} offer nothing for this PC right now."));
    }

    private async Task<EmulatorOffer> OfGitHub(EmulatorSource source, CancellationToken stop)
    {
        var nothing = new InvalidDataException(Say.It($"The makers of {source.Name} offer nothing for this PC right now."));
        var text = await Text($"https://api.github.com/repos/{source.Repository}/releases/latest", stop).ConfigureAwait(false) ?? throw nothing;
        try
        {
            using var json = JsonDocument.Parse(text);
            var version = json.RootElement.GetProperty("tag_name").GetString() ?? "";
            foreach (var one in json.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = one.GetProperty("name").GetString() ?? "";
                if (!Regex.IsMatch(name, source.File!, RegexOptions.CultureInvariant)) continue;
                // Never an address that somebody else wrote into the answer.
                if (!Uri.TryCreate(one.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var address) || address.Host != "github.com"
                    || !address.AbsolutePath.StartsWith($"/{source.Repository}/releases/download/", StringComparison.OrdinalIgnoreCase)) break;
                var digest = one.TryGetProperty("digest", out var given) && given.ValueKind == JsonValueKind.String ? given.GetString() : null;
                var hash = digest != null && Sha256().Match(digest) is { Success: true } match ? match.Groups[1].Value.ToLowerInvariant() : null;
                // Some have only one release that is replaced again and again. Its day says more than its name.
                var day = one.TryGetProperty("updated_at", out var at) && at.TryGetDateTime(out var when) ? when.ToString("yyyy-MM-dd") : "";
                return new(source.Name, Rolling().IsMatch(version) && day != "" ? day : version.TrimStart('v', '.'), name, one.GetProperty("size").GetInt64(), source.Licence, address, hash);
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { throw nothing; }
        throw nothing;
    }

    // Progress goes from 0 to 1. The result has a problem, or the emulator stands whole in its folder.
    public async Task<SetupResult> Get(EmulatorOffer offer, string[] programs, Action<double> progress, CancellationToken stop)
    {
        var target = Path.Combine(folder, offer.Emulator);
        try
        {
            if (Path.Exists(target)) return new(Say.It($"There is a folder for {offer.Emulator} already, and Sofaro never writes over one: {target}"));
            if (offer.Size is <= 0 or > Largest) return new(Say.It("The file has a strange size. Nothing was loaded."));
            using var work = new Work(folder);
            if (!Room(folder, offer.Size * 6)) return new(Say.It("There is not enough room on the drive."));
            // Its name decides how it is unpacked, but it never decides where it lies.
            var file = Path.Combine(work.Folder, offer.File.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? "file.7z" : "file.zip");
            var hash = await Load(offer.Address, file, offer.Size, part => progress(part * .9), stop).ConfigureAwait(false);
            if (offer.Sha256 != null && hash != offer.Sha256) return new(Say.It("The file is not the one its makers name: its checksum is another one. It was thrown away."));

            var inside = Path.Combine(work.Folder, "inside");
            Directory.CreateDirectory(inside);
            if (file.EndsWith(".zip")) Unzip(file, inside, stop);
            else if ((unpack7z ?? WithWindows)(file, inside, stop) is { } problem) throw new InvalidDataException(problem);
            Check(inside);
            progress(.97);
            // Most have one folder around everything.
            bool There() => programs.Any(program => File.Exists(Path.Combine(inside, program)));
            while (!There() && Directory.GetFiles(inside).Length == 0 && Directory.GetDirectories(inside) is [var only]) inside = only;
            if (!There()) return new(Say.It($"{programs[0]} is not in the file. Nothing was kept."));
            if (All.First(one => one.Name == offer.Emulator).Marker is { } marker)
                if (marker.EndsWith('/')) Directory.CreateDirectory(Path.Combine(inside, marker.TrimEnd('/')));
                else if (!File.Exists(Path.Combine(inside, marker))) File.WriteAllText(Path.Combine(inside, marker), "");
            File.WriteAllText(Path.Combine(inside, "loaded-by-sofaro.txt"), $"{offer.Emulator} {offer.Version}\r\n{offer.Address}\r\nSHA-256 {hash}\r\n{DateTime.Now:yyyy-MM-dd}\r\n");
            stop.ThrowIfCancellationRequested();
            Directory.Move(inside, target);
            progress(1);
            return new();
        }
        catch (InvalidDataException error) { return new(error.Message); }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Loading {offer.Emulator}: {error.Message}");
            return new(Say.It("It could not be loaded. Nothing was changed. Try it again later."));
        }
    }

    // A core of RetroArch, one file. Version is the day it was made. Licence comes from the list that RetroArch keeps of its cores.
    public async Task<EmulatorOffer> AskCore(string core, string? licence, CancellationToken stop)
    {
        var address = CoreAddress(core);
        if (await Head(address, stop).ConfigureAwait(false) is not { Size: > 0 and <= LargestCore } found) throw new InvalidDataException(Say.It("The makers of RetroArch do not offer this core right now."));
        return new(core, found.Day ?? "", $"{core}_libretro.dll.zip", found.Size, licence ?? Say.It("not named"), new(address), null);
    }

    // One that is there already is never replaced.
    public async Task<SetupResult> Core(EmulatorOffer offer, string cores, CancellationToken stop)
    {
        var name = $"{offer.Emulator}_libretro.dll";
        var target = Path.Combine(cores, name);
        try
        {
            if (File.Exists(target)) return new();
            using var work = new Work(folder);
            if (!Room(folder, offer.Size * 10) || !Room(cores, offer.Size * 10)) return new(Say.It("There is not enough room on the drive."));
            var file = Path.Combine(work.Folder, "core.zip");
            await Load(offer.Address, file, offer.Size, _ => { }, stop).ConfigureAwait(false);
            var inside = Path.Combine(work.Folder, "inside");
            Directory.CreateDirectory(inside);
            Unzip(file, inside, stop);
            if (!File.Exists(Path.Combine(inside, name))) return new(Say.It($"{name} is not in the file. Nothing was kept."));
            Directory.CreateDirectory(cores);
            // RetroArch can lie on another drive, and there a move is a copy. It gets its name only when it is whole.
            var part = target + ".part";
            File.Copy(Path.Combine(inside, name), part, true);
            using (var written = new FileStream(part, FileMode.Open, FileAccess.ReadWrite)) written.Flush(true);
            File.Move(part, target, false);
            return new();
        }
        catch (InvalidDataException error) { return new(error.Message); }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Loading the core {offer.Emulator}: {error.Message}");
            return new(Say.It("It could not be loaded. Nothing was changed. Try it again later."));
        }
    }

    // What a Sofaro that was cut off has left behind. One that still loads holds its folder.
    public void Clean()
    {
        try
        {
            if (!Directory.Exists(Path.Combine(folder, "_loading"))) return;
            foreach (var old in Directory.GetDirectories(Path.Combine(folder, "_loading")))
                try
                {
                    using (new FileStream(Path.Combine(old, Work.Mark), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) { }
                    Directory.Delete(old, true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // A folder for one loading, gone at its end.
    private sealed class Work : IDisposable
    {
        internal const string Mark = "in-use";
        internal readonly string Folder;
        private readonly FileStream mark;

        internal Work(string place)
        {
            Folder = Path.Combine(place, "_loading", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Folder);
            mark = new(Path.Combine(Folder, Mark), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }

        public void Dispose()
        {
            mark.Dispose();
            try { Directory.Delete(Folder, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private bool Room(string place, long bytes) => Free(place) >= bytes + Reserve;
    internal Func<string, long> Free { get; init; } = place => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(place))!).AvailableFreeSpace;

    internal static string CoreAddress(string core) => $"https://buildbot.libretro.com/nightly/windows/x86_64/latest/{Uri.EscapeDataString(core)}_libretro.dll.zip";

    // Asking

    // Redirects are followed here, and only to hosts that are known.
    private async Task<HttpResponseMessage> Send(HttpMethod method, Uri address, CancellationToken stop)
    {
        for (int hop = 0; hop <= Redirects; hop++)
        {
            if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo != "" || !Hosts.Contains(address.Host, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException(Say.It($"It leads to {address.Host}, and that is not a place of its makers. Nothing was loaded."));
            using var request = new HttpRequestMessage(method, address);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || response.Headers.Location is not { } next) return response;
            response.Dispose();
            address = next.IsAbsoluteUri ? next : new(address, next);
        }
        throw new HttpRequestException("led in circles");
    }

    // Quiet: null also when nobody answers.
    private async Task<string?> Text(string address, CancellationToken stop, bool quiet = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var answer = await Send(HttpMethod.Get, new(address), limit.Token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) return quiet || answer.StatusCode == HttpStatusCode.NotFound ? null : throw Silent();
            using var body = await answer.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var data = new byte[4 << 20];
            int length = await body.ReadAtLeastAsync(data, data.Length, false, limit.Token).ConfigureAwait(false);
            return length == data.Length ? null : System.Text.Encoding.UTF8.GetString(data, 0, length);
        }
        catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !stop.IsCancellationRequested) { return quiet ? null : throw Silent(); }

        static InvalidDataException Silent() => new(Say.It("Its makers do not answer right now. Try it again later."));
    }

    // Null: there is no such file. Any other answer says nothing about it.
    private async Task<(long Size, string? Day)?> Head(string address, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var answer = await Send(HttpMethod.Head, new(address), limit.Token).ConfigureAwait(false);
            if (answer.StatusCode == HttpStatusCode.NotFound) return null;
            answer.EnsureSuccessStatusCode();
            return answer.Content.Headers.ContentLength is { } size ? (size, answer.Content.Headers.LastModified?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) : null;
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !stop.IsCancellationRequested) { throw new InvalidDataException(Say.It("Its makers do not answer right now. Try it again later.")); }
    }

    // Gives the checksum. The size that was shown to the player is the one that comes, or nothing.
    private async Task<string> Load(Uri address, string file, long size, Action<double> progress, CancellationToken stop)
    {
        using var first = CancellationTokenSource.CreateLinkedTokenSource(stop);
        first.CancelAfter(Silence);
        HttpResponseMessage came;
        try { came = await Send(HttpMethod.Get, address, first.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("Nobody answers."); }
        using var answer = came;
        answer.EnsureSuccessStatusCode();
        using var body = await answer.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        using var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var part = new byte[1 << 17];
        long done = 0;
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
            idle.CancelAfter(Silence); // Without a single byte.
            int count;
            try { count = await body.ReadAsync(part, idle.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("It stands still."); }
            if (count == 0) break;
            if ((done += count) > size) throw new InvalidDataException(Say.It("The file is larger than its makers said. It was thrown away."));
            to.Write(part, 0, count);
            hash.AppendData(part, 0, count);
            progress(done / (double)size);
        }
        if (done != size) throw new IOException("It broke off.");
        to.Flush(true);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // Unpacking. The file comes from the internet, so nothing in it is believed.

    private void Unzip(string file, string to, CancellationToken stop)
    {
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > MostFiles || zip.Entries.Aggregate(0L, (sum, one) => Math.Min(Unpacked + 1, sum + Math.Clamp(one.Length, 0, Unpacked + 1))) > Unpacked) throw new InvalidDataException(Say.It("The file holds far too much. It was thrown away."));
        // How large it was packed says nothing about that. Something else can fill the drive meanwhile, so it is asked again on the way.
        var full = new InvalidDataException(Say.It("There is not enough room on the drive."));
        if (!Room(to, zip.Entries.Sum(one => one.Length))) throw full;
        long since = 0;
        var root = Path.GetFullPath(to) + Path.DirectorySeparatorChar;
        foreach (var one in zip.Entries)
        {
            stop.ThrowIfCancellationRequested();
            if (one.FullName.Length == 0) throw new InvalidDataException(Say.It("The file is damaged. It was thrown away."));
            var place = Path.GetFullPath(Path.Combine(to, one.FullName));
            if (!place.StartsWith(root, StringComparison.OrdinalIgnoreCase) || one.FullName.Contains(':')) throw new InvalidDataException(Say.It("The file wants to write outside of its folder. It was thrown away."));
            if (one.FullName[^1] is '/' or '\\')
            {
                Directory.CreateDirectory(place);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            // The file says itself how long each part is and what its checksum is. Nobody else compares them.
            using var from = one.Open();
            using var into = new FileStream(place, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[1 << 16];
            long length = 0;
            uint sum = uint.MaxValue;
            for (int count; (count = from.Read(buffer)) > 0;)
            {
                if ((length += count) > one.Length) break;
                if ((since += count) >= 16 << 20)
                {
                    stop.ThrowIfCancellationRequested();
                    if (!Room(to, -Reserve / 2)) throw full;
                    since = 0;
                }
                into.Write(buffer, 0, count);
                foreach (var value in buffer.AsSpan(0, count)) sum = Sums[(sum ^ value) & 255] ^ sum >> 8;
            }
            if (length != one.Length || ~sum != one.Crc32) throw new InvalidDataException(Say.It("The file is damaged. It was thrown away."));
        }
    }

    private static readonly uint[] Sums = [.. Enumerable.Range(0, 256).Select(number => { uint sum = (uint)number; for (int bit = 0; bit < 8; bit++) sum = (sum & 1) != 0 ? 0xEDB88320 ^ sum >> 1 : sum >> 1; return sum; })];

    // Windows 11 brings a program that reads .7z.
    private string? WithWindows(string file, string to, CancellationToken stop)
    {
        var program = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(program)) return Say.It("This Windows cannot unpack the file.");
        using var run = Process.Start(new ProcessStartInfo(program, ["-xf", Path.GetFileName(file), "-C", Path.GetFileName(to)]) { WorkingDirectory = Path.GetDirectoryName(file)!, // It cannot read every letter in a whole path.
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
        var said = run.StandardError.ReadToEndAsync(CancellationToken.None);
        for (long until = Environment.TickCount64 + 600_000; !run.WaitForExit(200);)
        {
            // Its content is only known afterwards, so the room on the drive is watched.
            if (!stop.IsCancellationRequested && Environment.TickCount64 < until && Room(to, -Reserve / 2)) continue;
            run.Kill();
            run.WaitForExit(5000);
            stop.ThrowIfCancellationRequested();
            return Say.It("Unpacking takes too long or too much room. Nothing was kept.");
        }
        if (run.ExitCode == 0) return null;
        Trace.TraceWarning($"Unpacking: {said.Result.Trim()}");
        return Say.It("The file could not be unpacked. Nothing was kept.");
    }

    // After either of them: no links, and not more than a program can need.
    private static void Check(string folder)
    {
        int files = 0;
        long bytes = 0;
        foreach (var one in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if ((one.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException(Say.It("The file wants to write outside of its folder. It was thrown away."));
            if (one is FileInfo file) (files, bytes) = (files + 1, bytes + file.Length);
            if (files > MostFiles || bytes > Unpacked) throw new InvalidDataException(Say.It("The file holds far too much. It was thrown away."));
        }
    }

    public static HttpClient CreateClient() => WebSource.CreateClient();

    [GeneratedRegex(@"href=""/?(?:releases/)?(\d{4})/")] private static partial Regex Month();
    [GeneratedRegex(@"/stable/(\d+\.\d+\.\d+)/")] private static partial Regex Stable();
    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})$")] private static partial Regex Sha256();
    [GeneratedRegex(@"^(latest|continuous|nightly|build-.*|[0-9a-f]{7,40})$")] private static partial Regex Rolling();
}
