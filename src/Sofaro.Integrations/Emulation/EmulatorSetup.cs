using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

// What would change in one file. Text is the whole new content.
public sealed record PlannedFile(string Path, bool Whole, PlannedValue[] Values, string Text, string? Before);
public sealed record PlannedValue(SetupTopic Topic, string Section, string Name, string? Before, string Now);

// Kind says which of the plans it is. Problem says why nothing can be changed. No files and no problem: everything is as it should be. OwnController: the player has chosen one, it stays.
public sealed record SetupPlan(string Emulator, string Program, PlannedFile[] Files, bool OwnController = false, string? Problem = null, PlanKind Kind = PlanKind.Preset)
{
    public bool Has(SetupTopic topic) => Files.Any(file => file.Whole ? topic == SetupTopic.Controller : file.Values.Any(value => value.Topic == topic));
    public bool Same(SetupPlan other) => Emulator == other.Emulator && Files.Select(file => (file.Path, file.Text, file.Before)).SequenceEqual(other.Files.Select(file => (file.Path, file.Text, file.Before)));
}

public enum PlanKind { Preset, Shortcuts, Shaders }

// Problem: nothing was changed, or what was changed is back. Kept: how many values the player has changed since, so they stayed.
public sealed record SetupResult(string? Problem = null, int Kept = 0);

/// <summary>Sets up emulators for the sofa and takes it back. Everything that is written into the folder of an emulator goes through here: never while it
/// runs, never without a copy that was read again, and only the values of its preset. The copies and the note of what was changed lie in Sofaro's own
/// folder, and nothing there is ever deleted.</summary>
public sealed class EmulatorSetup(string folder, UserFolders user, Func<string, bool>? running = null, TimeProvider? time = null, CultureInfo? language = null)
{
    private const long LongestFile = 4 * 1024 * 1024;
    // Every byte is one letter, so what is not changed stays the same byte, whatever its encoding is. All values of the presets are plain ASCII.
    private static readonly Encoding Bytes = Encoding.Latin1;
    private readonly Func<string, bool> running = running ?? IsRunning;
    private volatile Preset[] presets = EmulatorPresets.For(language ?? CultureInfo.CurrentUICulture);

    // The choice of the player. Null: as Windows.
    // Pad: the controller they hold.
    public void Speak(CultureInfo? culture, SetupPad pad = SetupPad.Xbox) => presets = EmulatorPresets.For(culture ?? language ?? CultureInfo.CurrentUICulture, pad);

    public static bool Knows(string emulator) => EmulatorPresets.All.Any(preset => preset.Emulator == emulator);

    // Everything the page shows of one emulator.
    public EmulatorSheet Sheet(InstalledEmulator emulator)
    {
        var plan = Plan(emulator);
        (seen[(emulator.Info.Name, false)], seen[(emulator.Info.Name, true)]) = (plan, PlanShortcuts(emulator));
        var topics = Enum.GetValues<SetupTopic>().Where(plan.Has).ToArray();
        return new(Knows(emulator.Info.Name), topics, plan.OwnController, plan.Problem, CanUndo(emulator.Info.Name), Shortcuts(emulator), emulator.Info.Name == EmulatorPresets.Refuses,
            presets.Any(preset => preset.Emulator == emulator.Info.Name && preset.XboxOnly),
            EmulatorPresets.All.Any(preset => preset.Emulator == emulator.Info.Name && preset.PadByHand));
    }

    // Where its settings lie. Null: nobody knows, or they are not there yet.
    internal string? HomeOf(InstalledEmulator emulator) => EmulatorPresets.All.FirstOrDefault(one => one.Emulator == emulator.Info.Name) is { } preset ? Home(preset, emulator.Program) : null;
    internal bool Runs(InstalledEmulator emulator) => running(emulator.Program);

    // Only looks.
    public SetupPlan Plan(InstalledEmulator emulator)
    {
        SetupPlan No(string problem) => new(emulator.Info.Name, emulator.Program, [], Problem: problem);
        if (presets.FirstOrDefault(one => one.Emulator == emulator.Info.Name) is not { } preset) return new(emulator.Info.Name, emulator.Program, []);
        try
        {
            if (Home(preset, emulator.Program) is not { } home) return No(Say.It($"Start {preset.Emulator} once, so it makes its settings. Then look again."));
            List<PlannedFile> files = [];
            bool own = false;
            foreach (var file in preset.Files)
            {
                if (file.Core is { } core && !emulator.Cores.Any(name => name.StartsWith(core + "_libretro", StringComparison.OrdinalIgnoreCase))) continue;
                var path = Real(Path.GetFullPath(Path.Combine(home, file.Path)));
                var before = Read(path);
                // An empty file is what a program leaves that has ended while it wrote.
                var text = string.IsNullOrWhiteSpace(before) ? file.Empty.ReplaceLineEndings() : before;
                if (file.Whole != null)
                {
                    // Line ends as the emulator writes them on this system.
                    var whole = file.Whole.ReplaceLineEndings();
                    if (before == whole) continue;
                    if (before == null || file.Untouched?.Invoke(text) == true) files.Add(new(path, true, [], whole, before));
                    else own = true;
                    continue;
                }
                bool taken = file.Taken?.Invoke(text) == true;
                own |= taken;
                List<PlannedValue> values = [];
                foreach (var value in file.Values)
                {
                    if (taken && value.Topic == SetupTopic.Controller || value.Only?.Invoke(text) == false) continue;
                    var now = SettingsText.Read(file.Kind, text, value.Section, value.Name, out bool clear);
                    if (!clear) return No(Say.It($"{Path.GetFileName(path)} has \"{value.Name}\" twice. Sofaro leaves it as it is."));
                    if (now == value.Value || value.Value == value.Standard && now == null || value.Standard != null && now != null && now != value.Standard && !Ours(preset.Emulator, path, value, now)) continue;
                    if (SettingsText.Write(file.Kind, text, value.Section, value.Name, value.Value) is not { } changed)
                    {
                        // Only older or newer versions have this one.
                        if (file.Kind == SettingsKind.Json && now == null) continue;
                        return No(Say.It($"{Path.GetFileName(path)} looks different than expected. Sofaro leaves it as it is."));
                    }
                    text = changed;
                    values.Add(new(value.Topic, value.Section, value.Name, now, value.Value));
                }
                if (values.Count > 0) files.Add(new(path, false, [.. values], text, before));
            }
            return new(preset.Emulator, emulator.Program, [.. files], own);
        }
        catch (InvalidDataException error) { return No(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return No(Say.It($"The settings of {preset.Emulator} could not be read.")); }
    }

    // It stands there because Sofaro has written it, so it may be changed again. Where the note cannot be read, nobody knows, and it stays.
    private bool Ours(string emulator, string path, PresetValue value, string now)
    {
        try { return Note(emulator).Files.FirstOrDefault(one => SamePath(one.Path, path))?.Values.Any(one => (one.Section, one.Name, one.Now) == (value.Section, value.Name, now)) == true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return false; }
    }

    // The shortcuts as they are, null when there is no RetroArch that has run once.
    public PadShortcuts? Shortcuts(InstalledEmulator emulator)
    {
        try { return RetroArch(emulator) is { } file && Read(file) is { } text ? PadShortcuts.Read(name => Plain(text, name)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // Its own menu would open together with Sofaro's, and "Set up" can change that. False where the player has buttons of their own, or nothing can be read.
    public bool MenuOpensToo(InstalledEmulator emulator)
    {
        try
        {
            return RetroArch(emulator) is { } file && Read(file) is { } text && PadShortcuts.MenuHold(name => Plain(text, name)) is { } hold
                && (Plain(text, "input_enable_hotkey_btn") != hold || Plain(text, "input_menu_toggle_btn") != "3");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    // Fills the empty places. Has no files when there is nothing to fill.
    public SetupPlan PlanShortcuts(InstalledEmulator emulator) => PlanValues(emulator, PlanKind.Shortcuts, SetupTopic.Shortcuts, text => PadShortcuts.Read(name => Plain(text, name)).Fill);

    // RetroArch shows shaders only when they are switched on, and after its installation they are not. Without a chosen one that changes nothing.
    public SetupPlan PlanShaders(InstalledEmulator emulator) => PlanValues(emulator, PlanKind.Shaders, SetupTopic.Picture, text => Plain(text, "video_shader_enable") == "true" ? [] : [("video_shader_enable", "true")]);

    // Single values of RetroArch.
    private SetupPlan PlanValues(InstalledEmulator emulator, PlanKind kind, SetupTopic topic, Func<string, (string Name, string Value)[]> wanted)
    {
        SetupPlan Of(PlannedFile[] files, string? problem = null) => new(emulator.Info.Name, emulator.Program, files, Problem: problem, Kind: kind);
        try
        {
            if (RetroArch(emulator) is not { } path || Read(path) is not { } before) return Of([], Say.It($"Start {emulator.Info.Name} once, so it makes its settings. Then look again."));
            var text = before;
            List<PlannedValue> values = [];
            foreach (var (name, value) in wanted(before))
            {
                var now = SettingsText.Read(SettingsKind.Ini, text, "", name, out _);
                if (SettingsText.Write(SettingsKind.Ini, text, "", name, $"\"{value}\"") is not { } changed) return Of([], Say.It($"{Path.GetFileName(path)} has \"{name}\" twice. Sofaro leaves it as it is."));
                text = changed;
                values.Add(new(topic, "", name, now, $"\"{value}\""));
            }
            return Of(values.Count == 0 ? [] : [new(path, false, [.. values], text, before)]);
        }
        catch (InvalidDataException error) { return Of([], error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Of([], Say.It($"The settings of {emulator.Info.Name} could not be read.")); }
    }

    private string? RetroArch(InstalledEmulator emulator) => emulator.Info.Name == "RetroArch" && EmulatorPresets.All.First(preset => preset.Emulator == "RetroArch") is var preset
        && Home(preset, emulator.Program) is { } home ? Real(Path.Combine(home, preset.Main)) : null;

    private static string? Plain(string text, string name) => SettingsText.Read(SettingsKind.Ini, text, "", name, out _)?.Trim('"');

    // What the page has shown last. Null: it never has.
    public SetupResult? ApplySeen(InstalledEmulator emulator, bool shortcuts) => seen.TryGetValue((emulator.Info.Name, shortcuts), out var plan) ? Apply(emulator, plan) : null;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, bool), SetupPlan> seen = [];

    // Seen is the plan that the player has said yes to.
    public SetupResult Apply(InstalledEmulator emulator, SetupPlan seen)
    {
        if (running(emulator.Program)) return new(Close(emulator.Info.Name));
        var plan = seen.Kind switch { PlanKind.Shortcuts => PlanShortcuts(emulator), PlanKind.Shaders => PlanShaders(emulator), _ => Plan(emulator) };
        if (plan.Problem != null) return new(plan.Problem);
        if (!plan.Same(seen)) return new(Say.It($"The settings of {plan.Emulator} have changed just now. Look again."));
        if (plan.Files.Length == 0) return new();
        List<PlannedFile> written = [];
        Noted? note = null;
        try
        {
            note = Note(plan.Emulator);
            var copies = Path.Combine(folder, plan.Emulator, (time ?? TimeProvider.System).GetLocalNow().ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(copies);
            List<NotedFile> noted = [.. note.Files];
            for (int i = 0; i < plan.Files.Length; i++)
            {
                var file = plan.Files[i];
                string? copy = null;
                if (file.Before != null)
                {
                    copy = Path.Combine(copies, $"{i + 1}-{Path.GetFileName(file.Path)}");
                    Create(copy, file.Before);
                    if (Read(copy) != file.Before) throw new IOException("The copy is not the same as the file.");
                }
                int old = noted.FindIndex(one => SamePath(one.Path, file.Path));
                var earlier = old < 0 ? null : noted[old];
                // What it had before Sofaro's very first change is the one that counts, as long as nobody else has changed the file since.
                bool untouched = earlier != null && file.Before != null && Hash(file.Before) == earlier.After;
                NotedValue[] values = [.. (earlier?.Values ?? []).Where(one => file.Values.All(value => (value.Section, value.Name) != (one.Section, one.Name))),
                    .. file.Values.Select(value => new NotedValue(value.Section, value.Name,
                        untouched && earlier!.Values.FirstOrDefault(one => (one.Section, one.Name) == (value.Section, value.Name)) is { } first ? first.Before : value.Before, value.Now))];
                var next = untouched ? earlier! with { After = Hash(file.Text), Values = values }
                    : new NotedFile(file.Path, KindOf(plan.Emulator, file), file.Whole, copy, file.Before == null ? null : Hash(file.Before), Hash(file.Text), earlier == null || file.Whole, values);
                if (old < 0) noted.Add(next);
                else noted[old] = next;
            }
            // The note first: if Sofaro or the PC stops in between, it knows what can be taken back.
            Save(plan.Emulator, new(Noted.Current, [.. noted]));
            foreach (var file in plan.Files)
            {
                if (Read(file.Path) != file.Before) throw new IOException("The file was changed just now.");
                Replace(file.Path, file.Text);
                written.Add(file);
            }
            return new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Trace.TraceWarning($"Setting up {plan.Emulator}: {error.Message}");
            bool back = true;
            foreach (var file in written)
                try
                {
                    if (file.Before != null) Replace(file.Path, file.Before);
                    else File.Move(file.Path, Aside(plan.Emulator, file.Path));
                }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException) { back = false; }
            // Then there is nothing new to undo either.
            if (back && note != null)
                try { Save(plan.Emulator, note); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
            return new(back ? Say.It($"The settings of {plan.Emulator} could not be written. Nothing was changed.")
                : Say.It($"Only a part of the settings of {plan.Emulator} could be written. Choose \"Undo\" to take it back."));
        }
    }

    public bool CanUndo(string emulator)
    {
        try { return Note(emulator).Files.Length > 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return false; }
    }

    // A file that nobody has touched since gets its old content back, byte for byte. In every other one only the values go back that are still Sofaro's.
    public SetupResult Undo(InstalledEmulator emulator)
    {
        var name = emulator.Info.Name;
        if (running(emulator.Program)) return new(Close(name));
        int kept = 0;
        List<NotedFile> left = [];
        try
        {
            foreach (var file in Note(name).Files)
                try { kept += Back(name, file); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Trace.TraceWarning($"Undo for {name}: {error.Message}");
                    left.Add(file);
                }
            Save(name, new(Noted.Current, [.. left]));
            return left.Count == 0 ? new(null, kept) : new(Say.It($"{Path.GetFileName(left[0].Path)} could not be written. Try it again."), kept);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Trace.TraceWarning($"Undo for {name}: {error.Message}");
            return new(Say.It($"What Sofaro has changed in {name} could not be read."));
        }
    }

    private int Back(string emulator, NotedFile file)
    {
        if (Read(file.Path) is not { } text) return 0; // The player has removed it, and nothing brings it back.
        if (file.First && Hash(text) == file.Before) return 0;
        if (Hash(text) == file.After && file.First)
        {
            if (file.Before == null)
            {
                File.Move(file.Path, Aside(emulator, file.Path));
                return 0;
            }
            if (file.Copy != null && Read(file.Copy) is { } copy && Hash(copy) == file.Before)
            {
                Replace(file.Path, copy);
                return 0;
            }
        }
        // The player has worked on the file that Sofaro made, so it belongs to them.
        if (file.Whole) return 1;
        int kept = 0;
        var back = text;
        foreach (var value in file.Values)
        {
            var now = SettingsText.Read(file.Kind, back, value.Section, value.Name, out bool clear);
            if (now == value.Before) continue;
            if (!clear || now != value.Now || SettingsText.Write(file.Kind, back, value.Section, value.Name, value.Before) is not { } changed) kept++;
            else back = changed;
        }
        if (back == text) return kept;
        var safe = Aside(emulator, file.Path);
        Create(safe, text);
        if (Read(safe) != text) throw new IOException("The copy is not the same as the file.");
        Replace(file.Path, back);
        return kept;
    }

    private string? Home(Preset preset, string program)
    {
        var own = Path.GetDirectoryName(program)!;
        foreach (var place in preset.Places)
        {
            var folder = Path.GetFullPath(place.Folder.Replace("{dir}", own).Replace("{roaming}", user.Roaming).Replace("{documents}", user.Documents));
            bool there = File.Exists(Path.Combine(folder, preset.Main));
            if (place.Marker == null ? there : Path.Exists(Path.Combine(own, place.Marker))) return there || preset.Fresh ? folder : null;
        }
        return null;
    }

    private static SettingsKind KindOf(string emulator, PlannedFile file) => EmulatorPresets.All.First(preset => preset.Emulator == emulator).Files
        .First(one => SamePath(Path.GetFileName(one.Path), Path.GetFileName(file.Path))).Kind;

    private static bool SamePath(string one, string other) => string.Equals(one, other, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Close(string emulator) => Say.It($"{emulator} is running. Close it first, because it writes its settings when it ends.");

    // By its name, whatever folder it runs from: two copies can share their settings.
    private static bool IsRunning(string program)
    {
        var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program));
        foreach (var one in found) one.Dispose();
        return found.Length > 0;
    }

    // A link stays one, only the file behind it changes.
    private static string Real(string path) => File.Exists(path) ? File.ResolveLinkTarget(path, true)?.FullName ?? path : path;

    private static string? Read(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > LongestFile) throw new InvalidDataException(Say.It($"{Path.GetFileName(path)} is too large for settings."));
        var bytes = File.ReadAllBytes(path);
        if (bytes is [0xff, 0xfe, ..] or [0xfe, 0xff, ..] || bytes.Contains((byte)0)) throw new InvalidDataException(Say.It($"{Path.GetFileName(path)} is no text that Sofaro can read."));
        return Bytes.GetString(bytes);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Bytes.GetBytes(text)));

    // Never replaces a file.
    private static void Create(string path, string text)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Bytes.GetBytes(text));
        file.Flush(flushToDisk: true);
    }

    // The old content or the new one, never half of it.
    private static void Replace(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = $"{path}.{Guid.NewGuid():N}.sofaro";
        try
        {
            Create(part, text);
            // Keeps the rights and the date of its creation.
            if (File.Exists(path)) File.Replace(part, path, null);
            else File.Move(part, path);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    // A new place for a file that is taken away or changed.
    private string Aside(string emulator, string path)
    {
        var place = Path.Combine(folder, emulator, "undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(place);
        return Path.Combine(place, Path.GetFileName(path));
    }

    private string NoteFile(string emulator) => Path.Combine(folder, emulator + ".json");

    private Noted Note(string emulator)
    {
        var path = NoteFile(emulator);
        if (!File.Exists(path)) return new(Noted.Current, []);
        var note = JsonSerializer.Deserialize(File.ReadAllBytes(path), SetupJson.Default.Noted) ?? throw new InvalidDataException("The note is empty.");
        return note.Version == Noted.Current ? note : throw new InvalidDataException($"The note has version {note.Version}.");
    }

    private void Save(string emulator, Noted note)
    {
        Directory.CreateDirectory(folder);
        Replace(NoteFile(emulator), Bytes.GetString(JsonSerializer.SerializeToUtf8Bytes(note, SetupJson.Default.Noted)));
    }
}

// Before and After are the hashes of the whole file, Copy is the file as it was. First: Copy is from before Sofaro's very first change.
internal sealed record NotedFile(string Path, SettingsKind Kind, bool Whole, string? Copy, string? Before, string After, bool First, NotedValue[] Values);
internal sealed record NotedValue(string Section, string Name, string? Before, string Now);
internal sealed record Noted(int Version, NotedFile[] Files)
{
    public const int Current = 1;
}

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, WriteIndented = true)]
[JsonSerializable(typeof(Noted))]
internal sealed partial class SetupJson : JsonSerializerContext;
