using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Local;

internal sealed record ChosenProgram(string Path, string[] Arguments, string? Title = null);

// Chooses the program that starts a game. A file that names it wins, otherwise the best score.
// The list of helpers and the score follow Lumen 1.5 (LocalGames.cs), extended by what real folders showed.
internal static partial class GameProgram
{
    private const int Deepest = 4, MostFolders = 2000, LongestList = 4 * 1024 * 1024;

    // Null when there is nothing to start, for example only a setup program.
    internal static ChosenProgram? Choose(string folder, CancellationToken stop)
    {
        if ((Readable(FromGog, folder) ?? Readable(FromPortList, folder)) is { } named) return named;
        var words = GameTitle.Words(Path.GetFileName(folder));
        var name = GameTitle.Plain(Path.GetFileName(folder));
        if (Tool().IsMatch(name)) return null;
        string? best = null;
        double highest = double.MinValue;
        bool whole = true;
        foreach (var (file, depth) in Programs(folder, name, stop, cut: () => whole = false))
        {
            double score = Score(file, depth, words, name);
            if (score <= highest) continue;
            highest = score;
            best = file;
        }
        // Half a search does not prove that there is no program. The folder then counts as not read.
        if (best == null && !whole) throw new IOException("Too many folders");
        return best == null ? null : new(best, []);
    }

    // Every program of the folder for the player to choose from, the best first and helpers at the end.
    internal static string[] All(string folder, int most, CancellationToken stop)
    {
        var words = GameTitle.Words(Path.GetFileName(folder));
        var name = GameTitle.Plain(Path.GetFileName(folder));
        return [.. Programs(folder, name, stop, helpers: true)
            .OrderBy(p => IsHelper(p.File, name)).ThenByDescending(p => Score(p.File, p.Depth, words, name)).Select(p => p.File).Take(most)];
    }

    // "Patch Quest" is a game although its program looks like a patch. Its folder has the same name.
    // A tool is never a game, whatever its folder is called.
    private static bool IsHelper(string file, string name) =>
        Path.GetFileNameWithoutExtension(file) is var program && (Helper().IsMatch(program) && GameTitle.Plain(program) != name || Tool().IsMatch(GameTitle.Plain(program)));

    private static double Score(string file, int depth, HashSet<string> words, string name)
    {
        var program = Path.GetFileNameWithoutExtension(file);
        var own = GameTitle.Words(program);
        int same = own.Count(words.Contains);
        double score = same * 30 + (same > 0 && same == own.Count ? 20 : 0);
        if (same == 0 && GameTitle.Plain(program) is { Length: > 2 } plain && (name.StartsWith(plain) || plain.StartsWith(name))) score += 30;
        score += depth switch { 0 => 25, 1 => 10, _ => -8 * depth };
        score += Math.Log10(Math.Max(1, new FileInfo(file).Length)) * 4;
        // Unity keeps the data of "Game.exe" in "Game_Data", so this one is certain.
        if (Directory.Exists(Path.Combine(Path.GetDirectoryName(file)!, program + "_Data"))) score += 100;
        if (program.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)) score += 15;
        // Beside it can lie a build for the developers with the same name, and that one is often larger.
        if (Path.GetFileName(Path.GetDirectoryName(file)) is { } place && Finished().IsMatch(place)) score += 5;
        if (program.Contains("launcher", StringComparison.OrdinalIgnoreCase)) score -= 6;
        return score;
    }

    // Sorted, so the same folder always gives the same answer.
    private static IEnumerable<(string File, int Depth)> Programs(string folder, string name, CancellationToken stop, bool helpers = false, Action? cut = null)
    {
        var open = new Queue<(string Folder, int Depth)>([(folder, 0)]);
        for (int seen = 0; seen < MostFolders && open.TryDequeue(out var next); seen++)
        {
            stop.ThrowIfCancellationRequested();
            string[] files;
            DirectoryInfo[] folders = [];
            try
            {
                files = Directory.GetFiles(next.Folder, "*.exe");
                if (next.Depth < Deepest) folders = new DirectoryInfo(next.Folder).GetDirectories();
            }
            // One folder inside that nobody may open must not hide the game. Only its own folder counts.
            catch (Exception error) when (next.Depth > 0 && error is (IOException or UnauthorizedAccessException))
            {
                cut?.Invoke();
                continue;
            }
            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
                if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && (helpers || !IsHelper(file, name)) && new FileInfo(file).LinkTarget == null)
                    yield return (file, next.Depth);
            foreach (var inner in folders.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                // A link can lead back up or into another game.
                if (inner.LinkTarget == null && !ToolFolder().IsMatch(inner.Name) && !inner.Name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                    open.Enqueue((inner.FullName, next.Depth + 1));
        }
        if (open.Count > 0) cut?.Invoke();
    }

    // A broken text, for example half a surrogate pair, shows only when it is used. Then the list does not count.
    private static ChosenProgram? Readable(Func<string, ChosenProgram?> list, string folder)
    {
        try { return list(folder); }
        catch (InvalidOperationException) { return null; }
    }

    // GOG writes goggame-<id>.info with the name and the start tasks, one for the game and one for each extra.
    private static ChosenProgram? FromGog(string folder)
    {
        foreach (var file in Directory.GetFiles(folder, "goggame-*.info").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (Stores.GogInfo.Read(folder, file) is { Extra: false, Program: { } program } info) return new(program, info.Arguments, info.Name);
        }
        return null;
    }

    // One line for the command line, taken apart as Windows does it: quotes keep parts together, also in the middle of a word,
    // and are no part of the value. A backslash counts only before a quote, two before one are one.
    internal static string[] Arguments(string line)
    {
        List<string> all = [];
        var one = new System.Text.StringBuilder();
        bool quoted = false, begun = false;
        for (int i = 0; i < line.Length; i++)
        {
            int slashes = 0;
            while (i < line.Length && line[i] == '\\') (slashes, i) = (slashes + 1, i + 1);
            bool quote = i < line.Length && line[i] == '"';
            one.Append('\\', quote ? slashes / 2 : slashes);
            begun |= slashes > 0;
            if (i == line.Length) break;
            if (quote && slashes % 2 == 0) (quoted, begun) = (!quoted, true);
            else if (!quote && !quoted && char.IsWhiteSpace(line[i]))
            {
                if (begun) all.Add(one.ToString());
                one.Clear();
                begun = false;
            }
            else
            {
                one.Append(line[i]);
                begun = true;
            }
        }
        if (begun) all.Add(one.ToString());
        return [.. all];
    }

    // Ports can bring recomplauncher.json, which names the program and its arguments.
    private static ChosenProgram? FromPortList(string folder)
    {
        var file = Path.Combine(folder, "recomplauncher.json");
        if (!File.Exists(file) || Parse(file) is not { } port || !port.TryGetProperty("start", out var start) ||
            start.ValueKind != JsonValueKind.Object) return null;
        if (List(start, "program").Select(name => Inside(folder, name)).FirstOrDefault(path => path != null) is not { } program) return null;
        var arguments = List(start, "args");
        // {config} and {input:...} are known only to that launcher. Without them the port asks by itself.
        return new(program, arguments.Any(a => a.Contains('{')) ? [] : arguments, Text(port, "name"));
    }

    private static JsonElement? Parse(string file)
    {
        // Damaged or held by another program: then the best program is chosen by itself.
        try
        {
            if (new FileInfo(file).Length > LongestList) return null;
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim() : null;

    private static string[] List(JsonElement from, string name) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)] : [];

    // An existing program inside the folder. A list must never start something elsewhere.
    internal static string? Inside(string folder, string? name)
    {
        if (name == null || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || Path.IsPathRooted(name)) return null;
        var path = Path.GetFullPath(Path.Combine(folder, name));
        return path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path) && !ByLink(folder, path) ? path : null;
    }

    // The program itself or a folder on the way to it leads somewhere else.
    internal static bool ByLink(string folder, string path)
    {
        if (new FileInfo(path).LinkTarget != null) return true;
        for (var at = Path.GetDirectoryName(path); at != null && at.Length > folder.Length; at = Path.GetDirectoryName(at))
            if (new DirectoryInfo(at).LinkTarget != null) return true;
        return false;
    }

    [GeneratedRegex("""
        ^( unins.* | .*setup.* | .*(install(er)?|config(uration|ure)?|settings) | install.* | .*redist.* | dxwebsetup | dotnet.* | ndp\d+.*
        | .*prereq.* | .*crash.* | .*bug_?report.* | notification_helper | 7z.* | (un)?rar | winrar | steam_?api.* | steamless.* | easyanticheat.* | eac.*
        | be(service|launcher).* | cefsharp.* | qtwebengineprocess | pythonw? | javaw? | node | directx.* | physx.* | oalinst | touchup | cleanup
        | activation.* | register.* | .*(?<!ob)server.* | .*dedicated.* | .*updat(e|er) | patch.* | repair.* | .*benchmark.* | .*editor.* | .*sdk.*
        | .*mod(manager|loader).* | .*[-_](cmd|build|extract|tool) | aria2c | ff(mpeg|probe|play) | createdump | .*helper.* | .*overlay.* | .*service.* )$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Helper();

    // Well-known programs that players keep beside or inside their games, as letters and digits only. Only names that no game has.
    [GeneratedRegex("""
        ^( losslessscaling | optiscaler.* | reshade(setup.*)? | specialk(32|64)? | skif(svc)? | cheatengine.* | ds4windows | joytokey | xpadder | antimicrox?
        | rewasd.* | msiafterburner.* | rtss | rivatuner.* | modorganizer2? | playnite((desktop|fullscreen)app)? | launchbox | heroicgameslauncher
        | steamrommanager.* | borderlessgaming | dlssswapper.* | displaydriveruninstaller | hwinfo(32|64)? | obs(studio|32|64) | wemod )$
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Tool();

    [GeneratedRegex("""
        ^( [._].* | setup.* | toolchain | tools? | .*redist.* | prerequisites | support | python.* | zig | clang | .*compiler.* | update-previous | backups?
        | logs? | mods? | cache | saves? | docs? | licen[cs]es | engine | sdk | src | node_modules
        | steamapps )$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ToolFolder();

    [GeneratedRegex("^(ship|shipping|retail)$", RegexOptions.IgnoreCase)]
    private static partial Regex Finished();
}
