namespace Sofaro.Core;

// Id stays, because the folder with the login has its name.
// Tabs: a whole browser with its address line, and not only one page.
public sealed record WebApp(string Id, string Name, string Address, bool Tabs = false);

/// <summary>Services for films, series and music that run in a browser window of their own, over the whole screen. Each has its own folder, so nothing
/// of the browser that the player uses is touched, and Sofaro never sees a password.</summary>
public static class WebApps
{
    private const string Prefix = "web:";
    public const string Browser = "msedge.exe";

    public static readonly WebApp[] All =
    [
        new("youtube", "YouTube", "https://www.youtube.com/"),
        new("netflix", "Netflix", "https://www.netflix.com/browse"),
        new("disney", "Disney+", "https://www.disneyplus.com/"),
        new("prime", "Prime Video", "https://www.primevideo.com/"),
        new("twitch", "Twitch", "https://www.twitch.tv/"),
        new("spotify", "Spotify", "https://open.spotify.com/"),
        new("browser", "Browser", "https://www.google.com/", Tabs: true)
    ];

    // A program of its own and no page, and only there when it is installed. It can be open already, and it stays open when the player leaves it:
    // a call goes on during a game.
    public static readonly WebApp Discord = new("discord", "Discord", "");
    public const string DiscordProgram = "Discord.exe";
    public static WebApp[] There(bool discord) => discord ? [.. All, Discord] : All;

    // Which program an app is, by the id of its session.
    public static string ProgramOf(string gameId) => gameId == IdOf(Discord) ? DiscordProgram : Browser;

    public static Game Start(string folder, string program) => new(IdOf(Discord), program, [], folder, Title: Discord.Name) { Joins = true };

    public static string IdOf(WebApp app) => Prefix + app.Id;
    public static bool Is(string gameId) => gameId.StartsWith(Prefix, StringComparison.Ordinal);
    public static WebApp? Of(string gameId) => Is(gameId) ? Array.Find(There(true), app => IdOf(app) == gameId) : null;

    // Ended so soon after its start, and nobody has closed it: something is wrong with the browser or with the folder.
    public static bool EndedAtOnce(TimeSpan? ran) => ran < TimeSpan.FromSeconds(8);

    // Where the browser keeps what belongs to this app.
    public static string Folder(string data, WebApp app) => Path.Combine(data, "web", app.Id);

    // Starts and ends like a game. The folder of the installation is the one of the app and never that of the browser: the player's own windows of the
    // same browser are no part of it, whether they were there before or come later.
    public static Game Start(WebApp app, string browser, string data)
    {
        var folder = Path.GetFullPath(Folder(data, app)); // As the tracker knows it, or it would take the app for a foreign browser.
        return new(IdOf(app), browser,
        [
            app.Tabs ? app.Address : "--app=" + app.Address, "--start-fullscreen", "--user-data-dir=" + folder,
            "--no-first-run", "--no-default-browser-check", "--disable-background-mode", "--disable-sync",
            // After the PC went off in the middle nobody wants to be asked about the last pages.
            "--hide-crash-restore-bubble",
            "--disable-features=msEdgeSidebarV2,Translate"
        ], folder, Title: app.Name);
    }
}
