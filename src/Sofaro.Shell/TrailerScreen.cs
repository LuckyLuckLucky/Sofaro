using System.Diagnostics;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Trailers;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// The stage of a trailer. TrailerStage decides, this shows and sounds. Nothing ever lies on the video.
// Clock and hints are the same on every screen and are drawn by Home.
internal sealed class TrailerScreen
{
    private const float Buffered = .5f, FirstSound = .15f;
    private const float Mute = -80;
    private const int Returns = 3; // Sound that comes and goes is worse than none.
    private const int LoadingMs = 300, SoundMs = 3_000;
    private readonly Control canvas = new() { Visible = false };
    private readonly TextureRect video = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
    private readonly AudioStreamPlayer speaker = new();
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private readonly bool silent;
    private readonly string profile;
    private System.Net.Http.HttpClient? http;
    private ShaderMaterial? material;
    private ImageTexture? light, colour;
    private byte[] brightness = [], tint = [];
    private TrailerPlayer? player;
    private TrailerClock clock = new();
    private readonly List<Task> closing = [];
    private AudioStreamGeneratorPlayback? feed;
    private float[]? rest;
    private int restAt, room;
    private long pushed;
    private bool runs, plays, held;
    private string file = "";
    private SteamTrailer? steam; // Null for a file.
    private LateSound? late;
    private bool without; // Sound that did not answer. The picture began alone.
    private long begun, pictureSince;
    private double length;
    private int returns;
    private double heardFrom; // The time of the first value that was given to Godot.
    private double shape = 1;
    private string title = "";
    private int skipped;

    // Silent: a test must not wake anybody up.
    internal TrailerScreen(Control parent, Look.Fonts fonts, string profile, bool silent)
    {
        this.profile = profile;
        this.fonts = fonts;
        this.silent = silent;
        paint = new(canvas, fonts);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.AddChild(video);
        canvas.AddChild(speaker);
        canvas.Draw += Draw;
        canvas.Resized += Place;
    }

    // Nothing holds the file any more. A game starts only then.
    internal bool Free
    {
        get
        {
            closing.RemoveAll(one => one.IsCompleted);
            return player == null && closing.Count == 0;
        }
    }

    internal double At => clock.At;
    internal int Skipped => skipped;

    internal void Start(string file)
    {
        Close();
        (this.file, steam, returns, length) = (file, null, 0, 0);
        Begin(0);
    }

    // A kept one that is not whole any more. Seen before Tick closes it.
    internal bool Damaged => player?.Problem != null && steam?.Damaged == true;

    private static ITrailerReader? Open(string name, bool picture) => !OperatingSystem.IsWindows() ? null : picture ? MediaReader.Picture(name) : MediaReader.Sound(name);

    // The same pieces from this PC. Null: it is gone.
    internal void StartKept(Func<Func<string, bool, ITrailerReader?>, SteamTrailer?> kept)
    {
        Close();
        (returns, length) = (0, 0);
        if ((steam = OperatingSystem.IsWindows() ? kept(Open) : null) != null) Begin(0);
    }

    // From the internet, piece by piece. Not larger than the stage is on this screen.
    internal void StartSteam(string address)
    {
        Close();
        (returns, length) = (0, 0);
        if (!OperatingSystem.IsWindows() || !SteamTrailer.Knows(address)) return;
        var stage = Look.TrailerFrame(canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        int most = (int)Math.Ceiling(stage.Height * canvas.GetWindow().Size.Y / canvas.Size.Y);
        steam = new(http ??= SteamTrailer.CreateClient(), TimeProvider.System, address, profile, most, Open);
        Begin(0);
    }

    private void Begin(double at)
    {
        (clock, skipped, runs, held, late) = (new(at), 0, false, false, null);
        (without, begun, pictureSince) = (false, System.Environment.TickCount64, 0);
        if (!OperatingSystem.IsWindows()) return;
        if (steam is { } from)
        {
            player = new(stop => from.Picture(at, stop), stop => from.Sound(at, stop), at);
            return;
        }
        var name = file;
        player = new(_ => OperatingSystem.IsWindows() ? MediaReader.Picture(name, at) : null, _ => OperatingSystem.IsWindows() ? MediaReader.Sound(name, at) : null, at);
    }

    // The picture that was there stays until the one at the new place is ready.
    internal void Jump(double seconds)
    {
        if (player is not { Length: > 1 } old || !runs) return;
        double at = Math.Clamp(clock.At + seconds, 0, old.Length - 1);
        End();
        steam = steam?.Again();
        Begin(at);
    }

    internal void Close()
    {
        if (player == null) return;
        End();
        canvas.Visible = false;
    }

    private void End()
    {
        player!.Close();
        closing.Add(player.Closed);
        player = null;
        NoSound();
    }

    private void NoSound()
    {
        speaker.Stop();
        (feed, rest, pushed) = (null, null, 0);
    }

    internal void Sound(bool on) => speaker.VolumeDb = on && !silent ? 0 : Mute;

    // Once per frame while something is open. Tells the stage what happened.
    internal TrailerOrder Tick(TrailerStage stage, string name, long now)
    {
        if (player == null) return stage.State == TrailerState.Opening ? stage.Broken(stage.Source, now) : TrailerOrder.None;
        if (player.Problem != null) return stage.Broken(stage.Source, now);
        // Sound that comes back after more than a second would be late to the end.
        if (player.Length > 0) length = player.Length;
        if (clock.Alone || without)
        {
            // Over the internet the rest can still come. A file has nothing more to say.
            if (steam != null && late == null && returns < Returns && player.HasSound && (feed != null || without))
            {
                late = new(feed == null ? player.SoundFrom : heardFrom + pushed / (double)player.Rate, player.Rate, player.Channels);
                if (rest != null && restAt < rest.Length) late.Add(rest[restAt..]);
            }
            if (feed != null) NoSound();
            // Nothing is taken in a pause, or all of the rest would be loaded.
            while (stage.State == TrailerState.Plays && player.Sound() is { } part) late?.Add(part);
            if (stage.State == TrailerState.Plays && late?.At(clock.At) is { } again)
            {
                // What is thrown away before this place is counted in From.
                (rest, restAt, heardFrom, late, without) = (again, 0, late.From, null, false);
                returns++;
                clock.Rejoin();
                Feed(player);
            }
        }
        else Feed(player);
        if (!runs)
        {
            // A jump can land behind the last picture, where only sound is left.
            if (player.Ended) return stage.OnStage ? stage.Ended(stage.Source) : stage.Broken(stage.Source, now);
            // Both are ready before the clock starts.
            if (player.HasPicture && pictureSince == 0) pictureSince = now;
            without = steam != null && !player.Ready && player.HasPicture && now - pictureSince >= SoundMs;
            if (!without && (!player.Ready || player.Rate > 0 && !player.SoundEnded && pushed < FirstSound * player.Rate))
            {
                // After a jump the picture of before still stands there.
                if (stage.OnStage && !held && now - begun >= LoadingMs)
                {
                    held = true;
                    canvas.QueueRedraw();
                }
                return TrailerOrder.None;
            }
            runs = true;
            stage.Shown(stage.Source);
            title = name;
            canvas.Visible = true;
            if (player.First() is { } first)
            {
                Show(first);
                player.Back(first);
            }
            canvas.QueueRedraw(); // Also in a pause.
        }
        bool play = stage.State == TrailerState.Plays;
        if (play != plays) canvas.QueueRedraw();
        plays = play;
        clock.Tick(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, feed == null || player.SoundEnded && Waiting == 0 ? null : Heard(player.Rate), play, steam != null && player.Waits);
        if (held != clock.Held) canvas.QueueRedraw();
        held = clock.Held;
        if (feed != null) speaker.StreamPaused = !play || held;
        if (clock.Slept) return stage.Interrupt();
        if (player.Due(clock.At, ref skipped) is { } due)
        {
            Show(due);
            player.Back(due);
        }
        if (play) canvas.QueueRedraw(); // The line below the video moves.
        return player.Ended ? stage.Ended(stage.Source) : TrailerOrder.None;
    }

    // Values that were given to Godot and not played yet.
    private int Waiting => feed == null ? 0 : Math.Max(0, room - feed.GetFramesAvailable());

    // Godot's own position goes on while nothing is there to play. What it really took does not.
    private double Heard(int rate) => (pushed - Waiting) / (double)rate + Math.Min(.05, AudioServer.GetTimeSinceLastMix()) - AudioServer.GetOutputLatency() + heardFrom;

    private void Feed(TrailerPlayer from)
    {
        if (!from.HasSound) return;
        if (feed == null)
        {
            if (rest == null) heardFrom = from.SoundFrom;
            speaker.Stream = new AudioStreamGenerator { MixRate = from.Rate, BufferLength = Buffered };
            speaker.Play();
            feed = speaker.GetStreamPlayback() as AudioStreamGeneratorPlayback;
            if (feed == null) return;
            speaker.StreamPaused = true;
            room = feed.GetFramesAvailable();
        }
        int free = feed.GetFramesAvailable(), channels = from.Channels;
        List<Vector2> part = [];
        while (part.Count < free)
        {
            if (rest == null || restAt + channels > rest.Length)
            {
                if ((rest = from.Sound()) == null) break;
                restAt = 0;
                continue;
            }
            var (left, right) = StereoMix.Of(rest.AsSpan(restAt, channels));
            part.Add(new(left, right));
            restAt += channels;
        }
        if (part.Count > 0 && feed.PushBuffer([.. part])) pushed += part.Count;
    }

    private void Show(TrailerPicture picture)
    {
        int points = picture.Width * picture.Height, w = TrailerPicture.Half(picture.Width), h = TrailerPicture.Half(picture.Height);
        if (brightness.Length != points || tint.Length != w * h * 2) (brightness, tint) = (new byte[points], new byte[w * h * 2]);
        picture.Data.AsSpan(0, points).CopyTo(brightness);
        picture.Data.AsSpan(points).CopyTo(tint);
        using var first = Image.CreateFromData(picture.Width, picture.Height, false, Image.Format.L8, brightness);
        using var second = Image.CreateFromData(w, h, false, Image.Format.Rg8, tint);
        if (light == null || light.GetWidth() != picture.Width || light.GetHeight() != picture.Height || shape != picture.Shape)
        {
            shape = picture.Shape;
            video.Material = material ??= new ShaderMaterial { Shader = new Shader { Code = Look.TrailerShader } };
            light?.Dispose();
            colour?.Dispose();
            video.Texture = light = ImageTexture.CreateFromImage(first);
            material.SetShaderParameter("colours", colour = ImageTexture.CreateFromImage(second));
            Place();
        }
        else
        {
            light.Update(first);
            colour!.Update(second);
        }
        material!.SetShaderParameter("hd", picture.Hd);
    }

    private void Place()
    {
        if (light == null) return;
        var place = Look.PlaceTrailer((int)Math.Round(light.GetWidth() * shape), light.GetHeight(), canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        (video.Position, video.Size) = (new(place.X, place.Y), new(place.Width, place.Height));
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        paint.Back(title.ReplaceLineEndings(" "), !plays ? " · Paused" : held ? " · Loading…" : "");
        if (length <= 0) return;
        var frame = Look.TrailerFrame(canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        var line = new Rect2(frame.X, canvas.Size.Y - Look.TrailerProgress, frame.Width, Look.TrailerProgressHeight);
        canvas.DrawRect(line, Look.SideTrack);
        canvas.DrawRect(new(line.Position, new(line.Size.X * (float)Math.Clamp(clock.At / length, 0, 1), line.Size.Y)), Look.White);
    }
}
