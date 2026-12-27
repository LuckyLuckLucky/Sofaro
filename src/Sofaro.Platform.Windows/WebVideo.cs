using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>YouTube's own player in a web view inside a window of ours. A new one for each trailer and nothing is kept ready,
/// because it brings seven processes with it. Everything is for the main thread of that window.</summary>
public sealed class WebVideo
{
    // A fixed technical name. YouTube wants to know who shows its player, and refuses one without a name.
    private const string Home = "https://sofaro.localhost";
    private const int LeastWidth = 480, LeastHeight = 270; // YouTube's own advice for the size of its player.

    [DllImport("user32", ExactSpelling = true)] private static extern nint SetFocus(nint window);

    private readonly nint window;
    private readonly bool silent;
    private readonly TaskCompletionSource gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Environment? environment;
    private CoreWebView2Controller? controller;
    private Rectangle place;
    private bool closed, visible;

    public WebTrailer Page { get; } = new();

    // Done when the last of its processes has ended. A game starts only then.
    public Task Gone => gone.Task;

    // Whether the runtime is on this PC. It belongs to Windows 11. Asks the registry, so not on the main thread.
    public static bool Available()
    {
        try
        {
            Loader();
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or DllNotFoundException or COMException or BadImageFormatException) { return false; }
    }

    public static bool IsLargeEnough(int width, int height) => width >= LeastWidth && height >= LeastHeight;

    // Set once for the process, before the library loads it. The program and its libraries are in different folders.
    private static readonly Lazy<bool> Set = new(() =>
    {
        var folder = Path.GetDirectoryName(typeof(WebVideo).Assembly.Location);
        if (!string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "WebView2Loader.dll"))) CoreWebView2Environment.SetLoaderDllFolderPath(folder);
        return true;
    });
    private static void Loader() => _ = Set.Value;

    // Folder: what the browser writes. The caller deletes it later. Silent: for tests, whatever the page does.
    public WebVideo(nint window, string folder, string id, bool sound, bool silent)
    {
        if (!WebTrailer.IsId(id)) throw new ArgumentException("Not an id of YouTube", nameof(id));
        (this.window, this.silent) = (window, silent);
        _ = Start(folder, id, sound);
    }

    private async Task Start(string folder, string id, bool sound)
    {
        try
        {
            Loader();
            // The player starts the trailer by pressing a button in Sofaro, which the browser does not see as a click.
            environment = await CoreWebView2Environment.CreateAsync(null, folder, new() { AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required" });
            if (closed) { End([]); return; }
            var made = await environment.CreateCoreWebView2ControllerAsync(window);
            controller = made;
            if (closed) { Shut(); return; }
            made.IsVisible = visible;
            made.ShouldDetectMonitorScaleChanges = false;
            made.RasterizationScale = 1;
            made.DefaultBackgroundColor = Color.Black;
            made.Bounds = place;
            // The controller belongs to Sofaro. A click into the video would take it away.
            made.GotFocus += (_, _) => SetFocus(window);
            var web = made.CoreWebView2;
            web.IsMuted = silent;
            web.Settings.AreDefaultContextMenusEnabled = web.Settings.AreDevToolsEnabled = web.Settings.IsStatusBarEnabled = false;
            web.WebMessageReceived += (_, message) =>
            {
                if (message.Source.StartsWith(Home + "/", StringComparison.Ordinal)) Page.Hear(message.TryGetWebMessageAsString());
            };
            web.ProcessFailed += (_, _) => Page.Hear("gone");
            web.NavigationStarting += (_, navigation) => navigation.Cancel = !navigation.Uri.StartsWith(Home + "/", StringComparison.Ordinal);
            // Links of YouTube stay usable. They open where the player reads his pages.
            web.NewWindowRequested += (_, request) =>
            {
                request.Handled = true;
                if (request.IsUserInitiated && Uri.TryCreate(request.Uri, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps) Open(address);
            };
            web.PermissionRequested += (_, request) => request.State = CoreWebView2PermissionState.Deny;
            web.DownloadStarting += (_, download) => download.Cancel = true;
            web.AddWebResourceRequestedFilter(Home + "/*", CoreWebView2WebResourceContext.All);
            var made2 = environment;
            web.WebResourceRequested += (_, request) => request.Response = made2.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(Html(id, sound))), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nReferrer-Policy: strict-origin-when-cross-origin\r\nCache-Control: no-store");
            web.Navigate(Home + "/player");
        }
        catch (Exception)
        {
            // Whatever is wrong with the browser of this PC: there is another kind of trailer.
            Page.Hear("gone");
            if (closed) Shut();
        }
    }

    private static void Open(Uri address)
    {
        try { using var opened = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static string Html(string id, bool sound) => $$"""
        <!doctype html><html><head><meta charset="utf-8"><style>html,body,#p{margin:0;width:100%;height:100%;background:#000;overflow:hidden;border:0}</style></head><body><div id="p"></div>
        <script>
        const say = text => chrome.webview.postMessage(text);
        let player;
        function onYouTubeIframeAPIReady() {
          player = new YT.Player('p', { host: 'https://www.youtube-nocookie.com', width: '100%', height: '100%', videoId: '{{id}}',
            playerVars: { autoplay: 0, controls: 0, disablekb: 1, fs: 0, rel: 0, playsinline: 1, iv_load_policy: 3, origin: location.origin },
            events: {
              onReady: () => { {{(sound ? "player.unMute()" : "player.mute()")}}; say('ready');
                setInterval(() => { const at = player.getCurrentTime(), all = player.getDuration(); if (at >= 0 && all >= 0) say('place ' + at.toFixed(2) + ' ' + all.toFixed(2)); }, 250); },
              onStateChange: e => say('state ' + e.data), onError: e => say('error ' + e.data),
              onAutoplayBlocked: () => { say('blocked'); player.mute(); player.playVideo(); } } });
        }
        </script><script src="https://www.youtube.com/iframe_api" onerror="say('gone')"></script></body></html>
        """;

    public void Place(Rectangle to)
    {
        if (place == to) return;
        place = to;
        if (controller != null) controller.Bounds = to;
    }

    // YouTube starts nothing that cannot be seen.
    public bool Visible
    {
        set
        {
            if (visible == value) return;
            visible = value;
            if (controller != null) controller.IsVisible = value;
        }
    }

    public void Play() => Say("playVideo()");
    public void Pause() => Say("pauseVideo()");
    public void Seek(double seconds) => Say(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"seekTo({seconds:0.00},true)"));
    public void Sound(bool on) => Say(on ? "unMute()" : "mute()");

    private async void Say(string what)
    {
        if (closed || controller == null || !Page.Ready) return;
        try { await controller.CoreWebView2.ExecuteScriptAsync("player." + what); }
        catch (Exception) { Page.Hear("gone"); }
    }

    // At once. While the browser still starts, it is closed as soon as it is there.
    public void Close()
    {
        if (closed) return;
        closed = true;
        if (controller != null) Shut();
        else if (Page.Failed) End([]);
    }

    private void Shut()
    {
        int[] processes = [];
        try
        {
            processes = environment?.GetProcessInfos().Select(info => info.ProcessId).ToArray() ?? [];
            controller?.Close();
        }
        catch (Exception) { } // It is gone already.
        controller = null;
        End(processes);
    }

    private void End(int[] processes)
    {
        environment = null;
        _ = Task.Run(async () =>
        {
            var limit = Stopwatch.StartNew();
            while (limit.Elapsed < TimeSpan.FromSeconds(10) && processes.Any(Runs)) await Task.Delay(20).ConfigureAwait(false);
            gone.TrySetResult();
        });
    }

    private static bool Runs(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
