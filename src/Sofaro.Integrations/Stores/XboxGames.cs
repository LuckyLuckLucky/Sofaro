using System.Xml;
using System.Xml.Linq;
using Sofaro.Core;
using Sofaro.Integrations.Local;
using Sofaro.Integrations.Steam;

namespace Sofaro.Integrations.Stores;

// What Windows knows about one game of the Xbox app or the Microsoft Store. Package is the full name of its package, with the version in it. Program lies
// below Folder, AppId is how the makers named it, and only some have. Folder is most often a link to where the game really lies.
public sealed record XboxEntry(string Package, string? Title, string? Folder, (string Program, string? AppId)[] Programs);

// The installed games of the Xbox app and the Microsoft Store, from the list that Microsoft's own Gaming Services keep in the registry. Works offline and
// without an account. Only games made for this (with a MicrosoftGame.config) stand in that list, so no ordinary app is ever taken for a game. Older games
// of the Store are missing there, and nothing on the PC tells them from an app.
// Entries is null when Windows did not let us read them. Opener is the Explorer of Windows: only Windows itself may start such a game.
public sealed class XboxGames(Func<XboxEntry[]?> entries, string opener, Func<string, string> real) : IGameSource
{
    private const string Helper = "GameLaunchHelper.exe"; // Most games name it in their manifest instead of their own program.
    private const long Largest = 4 << 20;
    public string Name => LibrarySources.Xbox;

    public SourceResult Read(CancellationToken stop)
    {
        var games = new Dictionary<string, FoundGame>(StringComparer.Ordinal);
        List<string> problems = [];
        if (entries() is not { } all) return new(LibrarySources.Xbox, false, [], "The list of games of the Xbox app could not be read.");
        foreach (var entry in all)
        {
            if (stop.IsCancellationRequested) return Result(false);
            try
            {
                // After an update an old version can stand beside the new one. The one that can be started counts.
                if (Game(entry) is { } game && (!games.TryGetValue(game.SourceKey, out var other) || game.State < other.State)) games[game.SourceKey] = game;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException) { problems.Add($"{SteamGames.Clean(entry.Title) ?? entry.Package} could not be read."); }
        }
        return Result(problems.Count == 0);

        SourceResult Result(bool complete) => new(LibrarySources.Xbox, complete, [.. games.Values], problems.Count == 0 ? null : string.Join(" ", problems));
    }

    private FoundGame? Game(XboxEntry entry)
    {
        // Extras and season passes have packages of their own, without a program.
        if (entry.Programs.Length == 0 || Family(entry.Package) is not { } family || entry.Folder is not { Length: > 0 } folder || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(folder)) return null;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        // Entries stay behind when a game is gone, and so do links to it. Only the drive tells whether it is just away.
        if (!IsThere(folder)) return Away(folder) ? new(LibrarySources.Xbox, family, "", "", InstallState.Offline) : null;
        var there = Path.TrimEndingDirectorySeparator(real(folder));
        var (program, wanted) = entry.Programs.FirstOrDefault(one => GameProgram.Inside(there, one.Program) != null) is { Program: not null } found ? found : entry.Programs[0];
        bool whole = GameProgram.Inside(there, program) != null;
        var app = App(there, program, wanted);
        var launch = whole && app != null ? new FoundLaunch(opener, [LauncherLink.ToApp(family, app)], Path.GetFileName(program.Replace('\\', '/')), ViaLauncher: true) : null;
        // "XboxGames\Title\Content": the folder above has the name of the game, and nothing else lies in it.
        var home = Path.GetFileName(there).Equals("Content", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(there) is { } above && Path.GetDirectoryName(above) != null ? above : there;
        var title = SteamGames.Clean(entry.Title);
        // A name that only Windows can look up.
        if (title == null || title.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) title = home != there ? Path.GetFileName(home) : entry.Package.Split('_')[0];
        return new(LibrarySources.Xbox, family, title, home, launch == null ? InstallState.Partial : InstallState.Ready, launch, "PC");
    }

    // "Maker.Game_1.2.0.0_x64__8wekyb3d8bbwe" is "Maker.Game_8wekyb3d8bbwe" in every version.
    internal static string? Family(string package) => package.Split('_') is { Length: 5 } parts && Plain(parts[0]) && Plain(parts[4]) ? $"{parts[0]}_{parts[4]}" : null;

    // The values come from files, so nothing but plain names gets into the address.
    private static bool Plain(string? name) => name is { Length: > 0 and < 200 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    // A link counts as a folder that is there, also when it leads nowhere any more. So the folder behind it is asked.
    public static bool IsThere(string? folder) => folder is { Length: > 0 } && Directory.Exists(Behind(folder));

    private static bool Away(string folder) => Path.GetPathRoot(Behind(folder)) is { Length: > 0 } drive && !Directory.Exists(drive);

    private static string Behind(string folder)
    {
        try { return new DirectoryInfo(folder).LinkTarget is { } target ? target.StartsWith(@"\\?\", StringComparison.Ordinal) ? target[4..] : target : folder; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return folder; }
    }

    // Under which name Windows starts it. That stands only in its manifest. Null: nobody can say.
    private static string? App(string folder, string program, string? wanted)
    {
        var file = new FileInfo(Path.Combine(folder, "AppxManifest.xml"));
        if (!file.Exists) return Plain(wanted) ? wanted : null;
        if (file.Length > Largest) throw new IOException("too large");
        // Nothing outside of the file is ever loaded.
        using var reader = XmlReader.Create(file.FullName, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        // What does not stand in the start menu is a tool of the game.
        (string Id, string Program)[] all = [.. XDocument.Load(reader).Descendants().Where(one => one.Name.LocalName == "Application" && Plain((string?)one.Attribute("Id"))
            && one.Elements().All(look => look.Name.LocalName != "VisualElements" || (string?)look.Attribute("AppListEntry") != "none"))
            .Select(one => ((string)one.Attribute("Id")!, (string?)one.Attribute("Executable") ?? ""))];
        static string Tidy(string path) => path.Replace('/', '\\').TrimStart('\\');
        return all.FirstOrDefault(one => one.Id == wanted).Id ?? all.FirstOrDefault(one => Tidy(one.Program).Equals(Tidy(program), StringComparison.OrdinalIgnoreCase)).Id
            ?? all.FirstOrDefault(one => Path.GetFileName(Tidy(one.Program)).Equals(Helper, StringComparison.OrdinalIgnoreCase)).Id ?? all.FirstOrDefault().Id;
    }
}
