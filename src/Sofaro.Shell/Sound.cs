using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Music;

namespace Sofaro.Shell;

// What Sofaro itself lets be heard: the small sounds of the buttons and the music of the player. Neither during a game or a trailer,
// nor while another window is in front. Loudness is only ever changed on a bus: to change it on a player that plays is an open
// fault of Godot 4.8 (issue 124217).
internal sealed class Sound : IMusicDecks, IDisposable
{
    private static readonly string[] Buses = ["Sounds", "Sounds soft", "Sounds softest"]; // For a single press, for some in a row and for many.
    private static readonly float[] Lower = [0, 8, 15]; // Decibels.
    private const double Later = 1; // Seconds after the start. Nothing of this belongs to the first picture.
    private const float Silence = -80;
    private static readonly string[] Decks = ["Music A", "Music B"];

    private sealed record Loaded(string Folder, string File, double At, AudioStream? Stream);

    private readonly Desk desk;
    private readonly Node parent;
    private readonly bool silent;
    private readonly MusicPlan plan = new();
    private readonly SoundRule rule = new();
    private readonly Dictionary<(Feel Feel, int Soft, int Step), AudioStreamPlayer> voices = [];
    private readonly AudioStreamPlayer[] players = [new() { Bus = Decks[0] }, new() { Bus = Decks[1] }];
    private readonly Dictionary<string, float> loud = []; // Set only when it changes. Never the number of a bus: it moves when another one goes, as that of the start screen does.
    private readonly MusicMixer mixer;
    private readonly string own;
    private readonly StreamWriter? trace;
    private System.Threading.Tasks.Task<Dictionary<(Feel Feel, int Step), short[]>>? making;
    private System.Threading.Tasks.Task<MusicFiles>? reading;
    private System.Threading.Tasks.Task<Loaded>? loading;
    private AudioStream? next; // Loaded, for the deck that plays next.
    private double age;
    private string? console; // The one that is chosen.
    private int step; // The last of the sounds for a move.
    private (Tune, ConsoleMusic, MusicFiles)? chosen; // What the plan knows of the settings.
    private bool ready, read, front, disposed;

    // Silent: a test must not wake anybody up. Everything happens, only the buses are mute.
    internal Sound(Desk desk, Node parent, bool silent)
    {
        (this.desk, this.parent, this.silent) = (desk, parent, silent);
        own = Path.Combine(desk.Folder, "music");
        mixer = new(plan, this);
        if (desk.Probe) trace = new(Path.Combine(desk.Folder, "sound.csv")) { AutoFlush = true };
        desk.OnFelt += Heard;
    }

    // For the settings. Null while music is off or the folder was not read yet.
    internal string? Help => read && desk.Settings.Music != Loudness.Off ? plan.Help(own) : null;

    // For the page that gives a console its music.
    internal MusicFiles? Files => read ? plan.Files : null; // Null: not read yet.
    internal string Own => own;
    internal string? OwnFolder(string console) => plan.OwnFolder(console);
    internal (string? Console, string? Choice)? Trial; // Heard now, whatever is chosen elsewhere.

    // Also while the game already runs outside Sofaro: it can be heard then.
    // And when nobody has been there for so long that the screensaver comes: a television does not play all night.
    private bool Quiet => !front || desk.Booting || desk.IdleMs > (desk.Settings.ScreensaverMinutes is > 0 and var minutes ? minutes : 10) * 60_000L || desk.Trailing || desk.Starting || desk.Flow.State is not (LaunchState.Browsing or LaunchState.StartFailed);

    private void Note(string what, string detail = "") => trace?.WriteLine($"{System.Environment.TickCount64},{what},{detail}");

    private void Heard(Feel feel)
    {
        // The question of a slow start is answered with buttons too.
        bool may = front && !desk.Trailing && desk.Flow.State is not (LaunchState.Running or LaunchState.Recovered);
        if (!ready || desk.Settings.Sounds == Loudness.Off || !may && feel != Feel.Return) return;
        if (rule.Take(feel, System.Environment.TickCount64) is not { } heard) return;
        if (feel == Feel.Move) step = (step + 1 + Random.Shared.Next(Tones.Moves - 1)) % Tones.Moves; // Never the same one twice.
        voices[(heard.Feel, heard.Soft, feel == Feel.Move ? step : 0)].Play();
        Note("sound", heard.Soft > 0 ? $"{heard.Feel} soft {heard.Soft}" : heard.Feel.ToString());
    }

    // Over a running game, when something was earned there. The only sound that does not ask who is in front.
    internal void Earned()
    {
        if (!ready || desk.Settings.Sounds == Loudness.Off) return;
        voices[(Feel.Launch, 0, 0)].Play();
        Note("sound", "earned");
    }

    internal static float Decibels(Loudness sounds) => sounds == Loudness.Normal ? -4 : -14;

    // Once per frame.
    internal void Tick(double delta, bool focused)
    {
        if (disposed) return;
        bool came = focused && !front;
        front = focused;
        if (!ready)
        {
            if ((age += delta) < Later) return;
            making ??= System.Threading.Tasks.Task.Run(() => Enum.GetValues<Feel>().SelectMany(feel => Enumerable.Range(0, feel == Feel.Move ? Tones.Moves : 1).Select(step => (Feel: feel, Step: step)))
                .ToDictionary(one => one, one => Tones.Of(one.Feel, one.Step)));
            if (!making.IsCompleted) return;
            Build(making.Result);
            ready = true;
        }
        for (int i = 0; i < Buses.Length; i++) Volume(Buses[i], Decibels(desk.Settings.Sounds) - Lower[i]);
        Music(delta, came);
    }

    private static AudioStreamWav Stream(short[] samples)
    {
        var data = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, data, 0, data.Length);
        return new() { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Tones.Rate, Data = data };
    }

    private void Build(Dictionary<(Feel Feel, int Step), short[]> tones)
    {
        foreach (var name in Buses.Concat(Decks))
        {
            AudioServer.AddBus();
            int bus = AudioServer.BusCount - 1;
            AudioServer.SetBusName(bus, name);
            AudioServer.SetBusMute(bus, silent);
            loud[name] = 0;
        }
        foreach (var (one, samples) in tones)
        {
            var stream = Stream(samples);
            for (int soft = 0; soft < (one.Feel == Feel.Move ? Buses.Length : 1); soft++)
            {
                // Played again it starts over, so sounds in a row never pile up.
                var voice = new AudioStreamPlayer { Stream = stream, Bus = Buses[soft] };
                parent.AddChild(voice);
                voices[(one.Feel, soft, one.Step)] = voice;
            }
        }
        foreach (var player in players) parent.AddChild(player);
    }

    private void Volume(string name, float decibels)
    {
        if (Mathf.IsEqualApprox(loud[name], decibels)) return;
        int bus = AudioServer.GetBusIndex(name);
        if (bus < 0) return;
        AudioServer.SetBusVolumeDb(bus, decibels);
        loud[name] = decibels;
    }

    private void Music(double delta, bool came)
    {
        bool on = desk.Settings.Music != Loudness.Off && !desk.SafeStart;
        if (!on && Trial == null) read = false;
        else Folders(came); // The page that gives a console its music shows the files also while music is off.
        if (loading is { IsCompleted: true }) Take(loading);
        var now = (desk.Settings.Tune, desk.Settings.ConsoleMusic, plan.Files);
        if (chosen != now)
        {
            chosen = now;
            plan.Choose(now.Tune, now.ConsoleMusic, OwnMusic.Find);
        }
        // A page that lies over the games changes nothing: the music goes on.
        console = desk.Page is WorldsPage worlds ? worlds.Console : desk.Screen is AppScreen.Home or AppScreen.Shelf or AppScreen.Details ? desk.List.ConsoleFilter : console;
        mixer.Tick(delta, on && read, Quiet, !on || !read ? null : Trial is { } trial ? Tried(trial) : plan.Folder(console));
    }

    private ((string?, string?) Trial, MusicFiles Files, int Broken, string? Place)? tried; // Asked in every picture.

    private string? Tried((string? Console, string? Choice) trial)
    {
        if (tried is not { } last || last.Trial != trial || last.Files != plan.Files || last.Broken != plan.Broken) tried = last = (trial, plan.Files, plan.Broken, plan.Find(trial.Console, trial.Choice));
        return last.Place;
    }

    // What the mixer wants done

    // Godot takes the whole file into memory, and looks at every frame of an MP3.
    void IMusicDecks.Load(string folder, string file, double at)
    {
        asking = file;
        loading = System.Threading.Tasks.Task.Run(() => new Loaded(folder, file, at, Load(file)));
    }

    void IMusicDecks.Play(int deck, double at)
    {
        players[deck].Stream = next;
        next = null;
        players[deck].Play((float)at);
    }

    void IMusicDecks.Pause(int deck, bool paused) => players[deck].StreamPaused = paused;
    bool IMusicDecks.Playing(int deck) => players[deck].Playing;
    double IMusicDecks.At(int deck) => players[deck].GetPlaybackPosition();
    private readonly float[] told = new float[2]; // What the trace knows of each deck. 0: nothing since it was last faded.

    // Asked back from Godot for the trace: written down is what the deck really has, not what was meant.
    void IMusicDecks.Level(int deck, float level)
    {
        float decibels = level <= 0 ? Silence : (desk.Settings.Music == Loudness.Normal ? -12 : -24) + 40 * (level - 1);
        Volume(Decks[deck], decibels);
        if (trace == null) return;
        if (level < 1) told[deck] = 0;
        // Not when the loudness has just changed: the last step of a fade can be too small to be one.
        else if (told[deck] != decibels)
        {
            told[deck] = decibels;
            Note("full", FormattableString.Invariant($"{Decks[deck]} {AudioServer.GetBusVolumeDb(AudioServer.GetBusIndex(players[deck].Bus)):F0}"));
        }
    }

    void IMusicDecks.Stop(int deck)
    {
        Note("end");
        players[deck].Stop();
        var stream = players[deck].Stream;
        players[deck].Stream = null;
        stream?.Dispose();
    }

    // Reads the folder when music is turned on, and again when the player comes back from another window: files can have been copied.
    private void Folders(bool came)
    {
        if (reading is { IsCompleted: true })
        {
            if (reading.IsCompletedSuccessfully)
            {
                plan.Take(reading.Result);
                Note("folder", $"{plan.Files.Count} in {plan.Files.Root}");
            }
            else GD.PushError($"Music folder: {reading.Exception!.InnerException}");
            (reading, read) = (null, true);
        }
        if (reading != null || read && !came) return;
        bool real = !desk.Probe;
        reading = System.Threading.Tasks.Task.Run(() =>
        {
            // So the player finds the place to copy to.
            try { Directory.CreateDirectory(own); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return MusicFolder.Read(own, () => real ? LumenJob.Find(null)?.Music() : null);
        });
    }

    private static AudioStream? Load(string file)
    {
        try
        {
            if (new FileInfo(file).Length > MusicFolder.Largest) return null;
            AudioStream? stream = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".mp3" => AudioStreamMP3.LoadFromFile(file),
                ".ogg" => AudioStreamOggVorbis.LoadFromFile(file),
                _ => AudioStreamWav.LoadFromFile(file)
            };
            if (stream is AudioStreamOggVorbis round) round.Loop = OwnMusic.Is(file);
            if (stream == null || stream.GetLength() > .1) return stream;
            stream.Dispose();
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    private string? asking; // The file that is being loaded.

    private void Take(System.Threading.Tasks.Task<Loaded> done)
    {
        loading = null;
        var (folder, file, at, stream) = done.IsCompletedSuccessfully ? done.Result : new Loaded("", asking!, 0, null);
        if (stream == null)
        {
            mixer.Broken(file);
            Note("broken", Path.GetFileName(file));
            GD.Print($"Music: {Path.GetFileName(file)} cannot be played.");
            return;
        }
        next = stream;
        if (mixer.Loaded(folder, file, at, out _)) Note("music", Path.GetFileName(file));
        else
        {
            next = null;
            stream.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        desk.OnFelt -= Heard;
        // No worker touches Godot after this.
        foreach (var work in new System.Threading.Tasks.Task?[] { making, reading, loading })
            try { work?.Wait(2000); }
            catch (AggregateException) { }
        if (loading is { IsCompletedSuccessfully: true }) loading.Result.Stream?.Dispose();
        foreach (var player in players)
        {
            player.StreamPaused = false;
            player.Stop();
            var stream = player.Stream;
            player.Stream = null;
            stream?.Dispose();
        }
        foreach (var voice in voices.Values) voice.Stop();
        foreach (var stream in voices.Values.Select(voice => voice.Stream).Distinct()) stream?.Dispose();
        if (!ready) foreach (var player in players) player.Free();
        trace?.Dispose();
    }
}
