using System.Globalization;

namespace Sofaro.Core;

public sealed record PcDrive(string Name, long Free);

// A game that brings an older copy of a file than Windows has. Windows then takes the old one.
public sealed record PcOldFile(string Game, string File, Version Version);

// What games need from this PC, as it is right now. A version is null when the file is not there.
public sealed record PcFacts(Version? Runtime64, Version? Runtime32, bool Vulkan, bool OldDirectX, bool Web, string Graphics, PcDrive[] Drives, PcOldFile[] Old);

/// <summary>The page "This PC": what a game can miss when it does not start. It only reads. Sofaro installs and changes nothing.
/// Painted like the settings.</summary>
public sealed class PcMenu
{
    // Newer games end at once with an older one (the rule of Lumen 1.5).
    public static readonly Version LeastRuntime = new(14, 40);
    private const string OldFiles = "Games with old files";

    /// <summary>The lines for a report. Only one of them names games. All others are words of Sofaro and stay as they are: in a large library a game is called "Driver",
    /// and "the <game 2629> of the graphics card" helps nobody (seen on 2026-12-27).</summary>
    public static string[] Report(IEnumerable<SettingsLine> lines, Func<string, string> clean) =>
        [.. lines.Select(line => (line.Name, Text: $"{line.Name.TrimEnd(':')}: {line.Value}. {line.Help}")).Select(line => line.Name == OldFiles ? clean(line.Text) : line.Text)];
    private const long LittleSpace = 10L << 30;

    private readonly Settings settings; // The screen of the settings paints this too.
    private PcFacts? facts;
    private bool failed, again;
    private int row;

    public SettingsView View { get; private set; }

    public PcMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    public void Take(PcFacts found)
    {
        string stood = View.Lines[row].Name;
        (facts, failed, again) = (found, false, false);
        row = Math.Max(0, Array.FindIndex(Lines(), line => line.Name == stood));
        View = Build();
    }

    public void Fail()
    {
        (failed, again) = (true, false);
        (facts, row) = (null, 0); // What was seen before says nothing about now.
        View = Build();
    }

    // The player asked for it. Without a word nobody could tell that it looked when nothing has changed.
    public void Again()
    {
        again = true;
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, View.Lines.Length - 1);
        if (next == row) return;
        row = next;
        View = Build();
    }

    // What is wrong comes first.
    private SettingsLine[] Lines()
    {
        if (failed) return [new("Could not be checked", "", "Open this page again in a moment.")];
        if (facts is not { } now) return [new("Looking…", "", "It also looks into the folders of your PC games. The first time that can take some seconds.")];
        List<(bool Wrong, SettingsLine Line)> all = [Runtime("64-bit", now.Runtime64), Runtime("32-bit", now.Runtime32),
            There("Vulkan", now.Vulkan, "Some games and emulators draw with it. It comes with the driver of the graphics card."),
            There("Older DirectX files", now.OldDirectX, "Many games from about 2005 to 2012 need them. Microsoft calls them \"DirectX End-User Runtimes (June 2010)\"."),
            There("Web part of Windows", now.Web, "Trailers from YouTube need it. Microsoft calls it \"WebView2 Runtime\"."),
            (now.Graphics == "", new("Graphics card", now.Graphics == "" ? "Unknown" : Card(now.Graphics), now.Graphics == "" ? "Windows names no graphics card." : $"With its driver: {now.Graphics}."))];
        foreach (var drive in now.Drives)
            all.Add((drive.Free < LittleSpace, new($"Space on {drive.Name}", $"{Size(drive.Free)} free", drive.Free < LittleSpace ? "That is little. Games need room for updates and saves." : "Your games lie on this drive.")));
        if (now.Old.Length > 0)
            all.Add((true, new(OldFiles, now.Old.Length == 1 ? "1 game" : $"{now.Old.Length} games",
                "If one of them does not start, an old file in its folder can be the reason: " + string.Join(", ", now.Old.Take(3).Select(one => $"{one.Game} ({one.File} {Short(one.Version)})")) + (now.Old.Length > 3 ? " and others." : "."))));
        return [.. all.OrderByDescending(one => one.Wrong).Select(one => one.Line)];
    }

    private static (bool, SettingsLine) Runtime(string bits, Version? version)
    {
        const string get = "Microsoft calls it \"Visual C++ Redistributable\".";
        string name = $"Visual C++, {bits}";
        return version == null ? (true, new(name, "Missing", "Many games and emulators do not start without it. " + get))
            : version < LeastRuntime ? (true, new(name, $"Old, {Short(version)}", "Newer games can end right at the start. A newer one brings all older ones along. " + get))
            : (false, new(name, Short(version), "Many games and emulators need it. This one is new enough."));
    }

    private static (bool, SettingsLine) There(string name, bool there, string help) => (!there, new(name, there ? "Found" : "Missing", help));

    // The first one, without the signs of its maker and the number of the driver behind it.
    private static string Card(string graphics)
    {
        var first = graphics.Split(", ")[0].Replace("(R)", "").Replace("(TM)", "");
        return first.LastIndexOf(' ') is > 0 and var end && char.IsAsciiDigit(first[^1]) && first[end..].Contains('.') ? first[..end] : first;
    }

    private static string Short(Version version) => $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    private static string Size(long bytes) => $"{(bytes >> 30).ToString("N0", CultureInfo.InvariantCulture)} GB";

    private SettingsView Build() => new(0, [.. Lines().Select((line, i) => again && i == row ? line with { Value = "Looking…" } : line)], row, settings, false, [(HintKey.Accept, "Look again"), (HintKey.Back, "Back")])
    { Heading = "This PC", Back = "Settings", Groups = ["What games need"] };
}
