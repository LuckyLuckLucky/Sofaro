using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sofaro.Core;

// The values the settings screen offers. Anything else in the file counts as invalid.
internal static class SettingsValues
{
    // Every language that at least one of the consoles knows.
    internal static readonly (string Culture, string Name)[] Languages =
        [("", "As Windows"), ("en", "English"), ("de", "German"), ("fr", "French"), ("es", "Spanish"), ("it", "Italian"), ("nl", "Dutch"), ("pt", "Portuguese"), ("pt-BR", "Portuguese (Brazil)"), ("ru", "Russian"), ("pl", "Polish"),
            ("sv", "Swedish"), ("da", "Danish"), ("nb", "Norwegian"), ("fi", "Finnish"), ("tr", "Turkish"), ("ja", "Japanese"), ("ko", "Korean"), ("zh-Hans", "Chinese (Simplified)"), ("zh-Hant", "Chinese (Traditional)")];
    internal static readonly (string Key, string Name, float Factor)[] TextSizes =
        [("Normal", "Normal", new Settings().TextFactor), ("Large", "Large", 1), ("VeryLarge", "Very large", 1.5f)];
    internal static readonly int[] Delays = Steps(150), Holds = Steps(300), Screensaver = [0, 3, 5, 10, 20], Backups = [1, 2, 3, 5, 10, 20, 50, 0], PictureSizes = [80, 90, 100];

    private static int[] Steps(int first) => Enumerable.Range(0, (1000 - first) / 50 + 1).Select(i => first + 50 * i).ToArray();
}

// settings.json in the profile folder. A file Sofaro does not understand is never overwritten.
public sealed class SettingsStore
{
    private const int Version = 1;
    private const string Failed = "Could not save settings";
    private const string Aside = "settings.unreadable-";
    private const string Lumen = "FromLumen";
    private const int Tries = 10;
    // Titles leave this PC only when nothing speaks against it. Without a readable answer of the player that is a no.
    // And no backup is deleted because of a number that nobody could read: all of them stay.
    private static readonly Settings Unread = new(LookUpGames: false) { BackupsKept = 0 };
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);
    private readonly string path;
    private readonly TimeProvider time;
    private readonly JsonObject root = []; // Keeps fields this version does not know.
    private readonly bool keep;
    private Settings saved;
    private long changed;
    private bool due;

    public Settings Current { get; private set; } = new();

    // Lumen's settings while its library is taken over. They are in the file before the library is, and leave it in the same
    // write that brings their values. So an end in between loses nothing.
    public PriorSettings? Owed { get; private set; }
    private PriorSettings? savedOwed;

    // There was no file with settings, and none that was damaged.
    public bool Fresh { get; }

    // One line for home. Null when all is well.
    public string? Message { get; private set; }

    // Pause is what happens between two tries to read a locked file. Only tests need another one.
    public SettingsStore(string folder, TimeProvider clock, Action? pause = null)
    {
        path = Path.Combine(folder, "settings.json");
        time = clock;
        saved = Current;
        try
        {
            var read = Parse(Load(pause ?? (() => Thread.Sleep(50))));
            if (read["Version"] is not JsonValue number || !number.TryGetValue(out int version) || version < 1)
                throw new JsonException("No version");
            if (version > Version)
            {
                keep = true;
                saved = Current = Unread;
                Message = "The settings belong to a newer Sofaro. Looking up games is off, and changes are not saved.";
                return;
            }
            // A broken text, for example half a surrogate pair, shows only when it is used. Also in unknown fields.
            _ = read.ToJsonString();
            saved = Current = Read(read);
            savedOwed = Owed = Note(read);
            root = read;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // The first start, or the one after a damaged file was put aside.
            if (Damaged(folder)) saved = Current = Unread;
            else Fresh = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Held by a virus scanner or a backup. That says nothing about its content.
            keep = true;
            saved = Current = Unread;
            Message = "The settings could not be read. Looking up games is off, and changes are not saved.";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            keep = !Preserve();
            saved = Current = Unread;
            Message = "The settings were damaged. Sofaro uses the defaults, and looking up games is off.";
        }
    }

    public void Change(Settings next)
    {
        if (next == Current) return;
        Current = next;
        changed = time.GetTimestamp();
        due = true;
    }

    // False: they are not in the file.
    public bool Owe(PriorSettings old)
    {
        Owed = old;
        Flush();
        if (savedOwed == old) return true;
        Owed = savedOwed;
        return false;
    }

    public void Settle(Settings next)
    {
        Owed = null;
        Change(next);
        Flush();
    }

    // Once per frame.
    public void Tick()
    {
        if (due && time.GetElapsedTime(changed) >= Quiet) Flush();
    }

    // Before a game starts, when the screen closes and at the end. A failed save is tried again here.
    public void Flush()
    {
        due = false;
        if (keep) return;
        if (Current == saved && Owed == savedOwed)
        {
            // The player went back to what the file holds, so there is nothing left that could not be saved.
            if (Message == Failed) Message = null;
            return;
        }
        try
        {
            Write();
            (saved, savedOwed) = (Current, Owed);
            if (Message == Failed) Message = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Message = Failed; }
    }

    // A virus scanner or a backup lets go after a moment. Later nothing is read any more: a screen could hold the old values.
    private byte[] Load(Action pause)
    {
        for (int left = Tries; ; left--)
        {
            try { return File.ReadAllBytes(path); }
            catch (Exception error) when (left > 1 && error is (IOException or UnauthorizedAccessException)
                && error is not (FileNotFoundException or DirectoryNotFoundException)) { pause(); }
        }
    }

    private static JsonObject Parse(byte[] data) =>
        JsonNode.Parse(data, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
            ?? throw new JsonException("Not an object");

    internal static Settings Read(JsonObject root)
    {
        var plain = new Settings();
        var size = SettingsValues.TextSizes.FirstOrDefault(s => s.Key == Value<string>("TextSize"));
        int symbols = Array.IndexOf(Enum.GetNames<ButtonSymbols>(), Value<string>("ButtonSymbols"));
        int keyboard = Array.IndexOf(Enum.GetNames<KeyLayout>(), Value<string>("Keyboard"));
        var read = new Settings(size.Key == null ? plain.TextFactor : size.Factor,
            Value<bool?>("ReducedMotion") ?? plain.ReducedMotion,
            symbols < 0 ? plain.Symbols : (ButtonSymbols)symbols,
            Value<bool?>("SwapConfirm") ?? plain.SwapConfirm,
            Step("RepeatDelayMs", SettingsValues.Delays, plain.RepeatDelayMs),
            Step("HoldMs", SettingsValues.Holds, plain.HoldMs),
            Value<bool?>("LookUpGames") ?? (!root.ContainsKey("LookUpGames") && plain.LookUpGames),
            keyboard < 0 ? plain.Keyboard : (KeyLayout)keyboard) { OfferImport = Value<bool?>("OfferImport") ?? plain.OfferImport,
            Trailers = Trailers(), TrailerSound = Value<bool?>("TrailerSound") ?? plain.TrailerSound,
            StartWith = Name("StartWith", plain.StartWith), Sounds = Name("Sounds", plain.Sounds), Music = Music(), Tune = Name("Tune", MusicBefore() ? Tune.Mine : plain.Tune), ConsoleMusic = Consoles(),
            ScreensaverMinutes = Step("ScreensaverMinutes", SettingsValues.Screensaver, plain.ScreensaverMinutes),
            GameLogos = Value<bool?>("GameLogos") ?? plain.GameLogos, TwelveHours = Value<bool?>("TwelveHours") ?? plain.TwelveHours, PauseGames = Value<bool?>("PauseInMenu") ?? plain.PauseGames,
            NewsSeen = Math.Max(0, Value<int?>("NewsSeen") ?? plain.NewsSeen),
            PictureSize = Step("PicturePercent", [.. SettingsValues.PictureSizes], 100) / 100f,
            HighContrast = Value<bool?>("HighContrast") ?? plain.HighContrast, Intro = Name("Intro", Value<bool?>("StartAnimation") == false ? Intro.Off : plain.Intro), // Once it was only on or off.
           
            Apps = Value<bool?>("Apps") ?? plain.Apps, AppsKnown = Value<bool?>("AppsKnown") ?? plain.AppsKnown, RetroArchTold = Value<bool?>("RetroArchTold") ?? plain.RetroArchTold,
            OnlineAchievements = Value<bool?>("OnlineAchievements") ?? (!root.ContainsKey("OnlineAchievements") && plain.OnlineAchievements),
            Discord = Value<bool?>("Discord") ?? plain.Discord, PlayMessages = Value<bool?>("PlayMessages") ?? plain.PlayMessages,
            ConvertGames = Value<bool?>("ConvertGames") ?? plain.ConvertGames, WatchForGames = Value<bool?>("WatchForGames") ?? plain.WatchForGames, ConsolesSpeak = Value<string>("ConsolesSpeak") is { } said && SettingsValues.Languages.Any(one => one.Culture == said) ? said : plain.ConsolesSpeak, BackupsKept = Step("BackupsKept", SettingsValues.Backups, root.ContainsKey("BackupsKept") ? 0 : plain.BackupsKept),
            HiddenLaunchers = Enum.GetValues<Launchers>().Where(one => (Value<string>("HiddenLaunchers") ?? "").Split(", ").Contains(one.ToString())).Aggregate(Launchers.None, (all, one) => all | one),
            GameFolders = Folders("GameFolders"), LeftFolders = Folders("LeftFolders", OwnFolders.Remembered),
            OwnModels = Value<bool?>("OwnModels") ?? plain.OwnModels, Renderer = Name("Renderer", plain.Renderer), First = Name("First", plain.First), InternetAnswered = Value<bool?>("InternetAnswered") ?? plain.InternetAnswered };
        // All three or none.
        var keys = read with { DetailsKey = Name("DetailsKey", plain.DetailsKey), SearchKey = Name("SearchKey", plain.SearchKey), PictureKey = Name("PictureKey", plain.PictureKey) };
        return keys.Pad.Whole ? keys : read;

        OwnFolders Folders(string name, int most = FolderMenu.Most) => root[name] is JsonArray places ? new(places.Select(one => one is JsonValue value && value.TryGetValue(out string? place) ? place : ""), most) : OwnFolders.None;

        // By its exact name: a number would mean another value once the list has changed.
        T Name<T>(string name, T other) where T : struct, Enum =>
            Array.IndexOf(Enum.GetNames<T>(), Value<string>(name)) is >= 0 and var at ? Enum.GetValues<T>()[at] : other;

        // Before Sofaro had music of its own it was off for everybody, and nobody had chosen that.
        Loudness Music() => Name("Music", plain.Music) is var loud && loud == Loudness.Off && !root.ContainsKey("Tune") ? plain.Music : loud;

        // There was only music of the player then. Who heard some had files, and keeps them.
        bool MusicBefore() => !root.ContainsKey("Tune") && Name("Music", Loudness.Off) != Loudness.Off;

        ConsoleMusic Consoles() => root["ConsoleMusic"] is not JsonObject all ? ConsoleMusic.None
            : all.Aggregate(ConsoleMusic.None, (now, one) => one.Value is JsonValue value && value.TryGetValue(out string? choice) ? now.With(one.Key, choice) : now);

        // Once it was only on or off.
        TrailerMode Trailers() => Value<bool?>("Trailers") is { } on ? on ? TrailerMode.Stream : TrailerMode.Off
            : Enum.TryParse(Value<string>("Trailers"), out TrailerMode mode) && Enum.IsDefined(mode) ? mode : plain.Trailers;
        T? Value<T>(string name) => root[name] is JsonValue value && value.TryGetValue(out T? found) ? found : default;
        int Step(string name, int[] steps, int other) => Value<int?>(name) is { } ms && steps.Contains(ms) ? ms : other;
    }

    private static PriorSettings? Note(JsonObject root)
    {
        try { return root[Lumen]?.Deserialize<PriorSettings>(); }
        catch (JsonException) { return null; }
    }

    private void Write()
    {
        if (Owed == null) root.Remove(Lumen);
        else root[Lumen] = JsonSerializer.SerializeToNode(Owed);
        Put(root, Current);
        Save(path, root);
    }

    internal static void Put(JsonObject root, Settings now)
    {
        root["Version"] = Version;
        root["TextSize"] = SettingsValues.TextSizes.First(s => s.Factor == now.TextFactor).Key;
        root["ReducedMotion"] = now.ReducedMotion;
        root["ButtonSymbols"] = now.Symbols.ToString();
        root["SwapConfirm"] = now.SwapConfirm;
        root["RepeatDelayMs"] = now.RepeatDelayMs;
        root["HoldMs"] = now.HoldMs;
        root["LookUpGames"] = now.LookUpGames;
        root["Keyboard"] = now.Keyboard.ToString();
        root["OfferImport"] = now.OfferImport;
        root["Trailers"] = now.Trailers.ToString();
        root["TrailerSound"] = now.TrailerSound;
        root["StartWith"] = now.StartWith.ToString();
        root["Sounds"] = now.Sounds.ToString();
        root["Music"] = now.Music.ToString();
        root["Tune"] = now.Tune.ToString();
        root["ConsoleMusic"] = new JsonObject(now.ConsoleMusic.All.Select(one => KeyValuePair.Create(one.Key, (JsonNode?)one.Value)));
        root["ScreensaverMinutes"] = now.ScreensaverMinutes;
        root.Remove("ConsoleSounds"); // Each console had a sound of its own, until task 120.
        root["PicturePercent"] = (int)MathF.Round(now.PictureSize * 100);
        root["NewsSeen"] = now.NewsSeen;
        root["HighContrast"] = now.HighContrast;
        root["GameLogos"] = now.GameLogos;
        root["TwelveHours"] = now.TwelveHours;
        root["PauseInMenu"] = now.PauseGames;
        root.Remove("PauseGames"); // It was off for everybody until 1.0, and written down although nobody had chosen that. The game went on under the menu.
        root["DetailsKey"] = now.DetailsKey.ToString();
        root["SearchKey"] = now.SearchKey.ToString();
        root["PictureKey"] = now.PictureKey.ToString();
        root["Intro"] = now.Intro.ToString();
        root.Remove("StartAnimation");
        root["Apps"] = now.Apps;
        root["AppsKnown"] = now.AppsKnown;
        root["RetroArchTold"] = now.RetroArchTold;
        root["OnlineAchievements"] = now.OnlineAchievements;
        root["Discord"] = now.Discord;
        root["PlayMessages"] = now.PlayMessages;
        root["WatchForGames"] = now.WatchForGames;
        root["ConsolesSpeak"] = now.ConsolesSpeak;
        root["ConvertGames"] = now.ConvertGames;
        root["BackupsKept"] = now.BackupsKept;
        root["HiddenLaunchers"] = now.HiddenLaunchers.ToString();
        root["GameFolders"] = new JsonArray([.. now.GameFolders.All.Select(one => (JsonNode?)one)]);
        root["LeftFolders"] = new JsonArray([.. now.LeftFolders.All.Select(one => (JsonNode?)one)]);
        root["OwnModels"] = now.OwnModels;
        root["Renderer"] = now.Renderer.ToString();
        root["First"] = now.First.ToString();
        root["InternetAnswered"] = now.InternetAnswered;
    }

    // The old file stays whole until the new one is on the disk.
    internal static void Save(string path, JsonObject root)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(stream, new() { Indented = true })) root.WriteTo(writer);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static bool Damaged(string folder)
    {
        try { return Directory.EnumerateFiles(folder, Aside + "*.json").Any(); }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }

    private bool Preserve()
    {
        var stamp = time.GetUtcNow().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        try
        {
            File.Move(path, Path.Combine(Path.GetDirectoryName(path)!, $"{Aside}{stamp}.json"));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
