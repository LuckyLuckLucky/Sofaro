using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sofaro.Core;

// Where such a file can lie: the documents of the player, or a stick.
public sealed record TransferPlace(string Name, string Folder);
public sealed record TransferFile(string Path, string Place, DateTime Written);

// The settings as one file for another PC. Never a key, a game or a folder: those are not in the settings.
public static class SettingsTransfer
{
    private const string Mark = "SofaroSettings", Begins = "Sofaro-settings-";
    private const int Version = 1, Longest = 64 * 1024, Most = 20;

    // What belongs to one PC: its graphics card, and which questions were answered there. And how many backups stay: a smaller
    // number from somewhere else would delete some here, and the settings of before do not bring them back.
    private static readonly string[] Stay = ["Version", "Renderer", "First", "InternetAnswered", "OfferImport", "AppsKnown", "RetroArchTold", "BackupsKept", "NewsSeen", "GameFolders", "LeftFolders"];
    // The player allows the internet on each PC. A file can only say no.
    private static readonly string[] OnlyOff = ["LookUpGames", "OnlineAchievements", "Discord"];

    // These are valid only together.
    private static readonly string[] Buttons = ["DetailsKey", "SearchKey", "PictureKey"];

    // For the report, one line for each value.
    public static string[] Lines(Settings now)
    {
        JsonObject values = [];
        SettingsStore.Put(values, now);
        values["ConsoleMusic"] = now.ConsoleMusic.All.Count(); // Which songs somebody has helps nobody.
        values["GameFolders"] = now.GameFolders.All.Length; // A path can hold a name.
        values["LeftFolders"] = now.LeftFolders.All.Length;
        return [.. values.Select(one => $"{one.Key}: {one.Value}")];
    }

    // The path of the new file. An older one of the same day stays.
    public static string Write(string folder, Settings now, DateTime today)
    {
        JsonObject values = [];
        SettingsStore.Put(values, now);
        foreach (var name in Stay) values.Remove(name);
        for (int i = 1; ; i++)
        {
            var path = Path.Combine(folder, $"{Begins}{today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{(i == 1 ? "" : $"-{i}")}.json");
            if (File.Exists(path)) continue;
            SettingsStore.Save(path, new() { [Mark] = Version, ["Settings"] = values });
            return path;
        }
    }

    // The newest first. A place that cannot be read has none.
    public static TransferFile[] Find(IEnumerable<TransferPlace> places)
    {
        List<TransferFile> found = [];
        foreach (var place in places)
        {
            try { found.AddRange(new DirectoryInfo(place.Folder).EnumerateFiles(Begins + "*.json").Where(file => file.Length <= Longest).Select(file => new TransferFile(file.FullName, place.Name, file.LastWriteTime))); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return [.. found.OrderByDescending(file => file.Written).ThenBy(file => file.Path, StringComparer.Ordinal).Take(Most)];
    }

    // The settings of this PC with the values of the file. What it does not name, or names wrongly, stays as it is here.
    // Null when it is no such file, or one of a newer Sofaro.
    public static Settings? Read(string path, Settings now)
    {
        try
        {
            if (new FileInfo(path).Length > Longest) return null;
            if (JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { AllowDuplicateProperties = false }) is not JsonObject root || root["Settings"] is not JsonObject values ||
                root[Mark] is not JsonValue number || !number.TryGetValue(out int version) || version is < 1 or > Version) return null;
            JsonObject known = [];
            SettingsStore.Put(known, now);
            foreach (var group in known.Select(one => one.Key).Except(Stay).GroupBy(name => Buttons.Contains(name) ? Buttons[0] : name).Select(group => group.ToArray()).ToArray())
            {
                var here = group.ToDictionary(name => name, name => known[name]!.DeepClone());
                foreach (var name in group)
                    if (values[name] is { } value && (value is JsonValue || name == "ConsoleMusic" && value is JsonObject) && !(OnlyOff.Contains(name) && !(value.AsValue().TryGetValue(out bool on) && !on))) known[name] = value.DeepClone();
                // One that this Sofaro does not know would become the plain value.
                JsonObject again = [];
                SettingsStore.Put(again, SettingsStore.Read(known));
                if (group.Any(name => !JsonNode.DeepEquals(again[name], known[name]))) foreach (var (name, old) in here) known[name] = old;
            }
            return SettingsStore.Read(known);
        }
        // A text with half a sign in it is only found when it is used.
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }
}

public enum TransferOrder { None, Save, Take }

/// <summary>The page "Settings for another PC": saves them to a file, and takes one over after a second press. Painted like the settings.</summary>
public sealed class TransferMenu
{
    private readonly Settings settings; // The screen of the settings paints this too.
    private TransferPlace[]? places;
    private TransferFile[] files = [];
    private (string Path, string Value, string Help)? said; // What was done with this place or file.
    private string? sure; // The file that the player was asked about.
    private int row;

    public SettingsView View { get; private set; }

    public TransferMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    public void Take(TransferPlace[] there, TransferFile[] found)
    {
        string? stood = row >= (places?.Length ?? 0) && row - (places?.Length ?? 0) < files.Length ? files[row - places!.Length].Path : null;
        (places, files) = (there, found);
        // The question was about that file and no other.
        if (sure != null && files.All(file => file.Path != sure)) sure = null;
        if (stood != null && Array.FindIndex(files, file => file.Path == stood) is >= 0 and var at) row = places.Length + at;
        row = Math.Clamp(row, 0, Math.Max(0, places.Length + files.Length - 1));
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, View.Lines.Length - 1);
        if (next == row) return;
        (row, sure) = (next, null);
        View = Build();
    }

    // The place to save to, or the file to take over after the second press.
    public (TransferOrder Order, string Path) Accept()
    {
        if (places == null || places.Length + files.Length == 0) return default;
        if (row < places.Length) return (TransferOrder.Save, places[row].Folder);
        string path = files[row - places.Length].Path;
        bool yes = sure == path;
        (sure, said) = (yes ? null : path, null);
        View = Build();
        return yes ? (TransferOrder.Take, path) : default;
    }

    // To the place or the file it was about, also when the player has gone on.
    public void Say(string path, string value, string help)
    {
        said = (path, value, help);
        View = Build();
    }

    // False: the page closes.
    public bool Back()
    {
        if (sure == null) return false;
        sure = null;
        View = Build();
        return true;
    }

    private SettingsLine[] Lines()
    {
        if (places == null) return [new("Looking…", "", "")];
        if (places.Length + files.Length == 0) return [new("No place for a file", "", "Plug in a USB stick and open this page again.")];
        return [.. places.Select(place => new SettingsLine($"Save to {place.Name}", "", "One small file with your settings. Take it to the other PC and open this page there. Keys and games are not in it.", Opens: true)),
            .. files.Select(file => new SettingsLine($"Take from {file.Place}", sure == file.Path ? "Take over now?" : file.Written.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
                $"{Path.GetFileName(file.Path)}, written at {DayTime.Text(file.Written)}. Your settings of today are kept. Whether Sofaro may use the internet is never switched on by this.", Opens: true))];
    }

    private string? Of(int at) => places == null || at >= places.Length + files.Length ? null : at < places.Length ? places[at].Folder : files[at - places.Length].Path;

    private SettingsView Build() => new(0, [.. Lines().Select((line, i) => said is { } last && last.Path == Of(i) ? line with { Value = last.Value, Help = last.Help } : line)], row, settings, false,
        places is not { Length: var many } || many + files.Length == 0 ? [(HintKey.Back, "Back")] : [(HintKey.Accept, row < many ? "Save" : sure != null ? "Yes, take over" : "Take over"), (HintKey.Back, sure != null ? "No" : "Back")])
    { Heading = "Settings for another PC", Back = "Settings", Groups = ["One file"] };
}
