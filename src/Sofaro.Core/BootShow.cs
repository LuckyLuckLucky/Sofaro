namespace Sofaro.Core;

// Which start screen the player sees. The names stand in the settings file, and the files are called so (Sofaro.Integrations/Boot).
public enum Intro { Years, Lamp, Cartridge, Logo, Colours, Row, Spotlight, Off }

public static class Intros
{
    // In the order of Intro, as the settings and the setup show them.
    public static readonly string[] Names = ["Through the years", "The lamp", "The cartridge", "The logo", "Consoles in colour", "Consoles in a row", "The spotlight", "Off"];
    public static string Name(this Intro intro) => Names[(int)intro];
}

// Cover: how much of home the start screen hides, 1 is all of it. Name: how clearly the name stands there, only without a video.
public readonly record struct BootFrame(double Cover, double Name);

/// <summary>The start screen. It lies over a home that can be used already and never holds anything up.</summary>
/// <remarks>Without a video it counts pictures and not only time: at the start one of them can take long, and nothing may be skipped because of that.
/// A press ends it. A direction is for home as well, everything else only ends it: nobody starts a game that they cannot see yet.</remarks>
/// <param name="length">Of the video, in seconds. Null: there is none, or the player wants no motion. Then only the name stands there for a moment.</param>
public sealed class BootShow(double? length)
{
    public const double Still = 1.0; // Seconds.
    private const double Longest = .05, Fade = .15, Opens = .35, Late = 1.5;
    private double at, waited;
    private double? ending; // Since the press.
    private double left = 1;

    public bool Open { get; private set; } = true;
    public BootFrame Frame { get; private set; } = new(1, length == null ? 1 : 0);

    // Position: how far the video is. A video that does not begin is no reason to look at a black screen.
    public void Tick(double delta, double position = 0)
    {
        if (!Open) return;
        delta = Math.Clamp(delta, 0, Longest);
        if (ending is { } since)
        {
            double t = Math.Min(1, (since + delta) / Fade);
            ending = since + delta;
            Frame = new(left * (1 - t), length == null ? 1 - t : 0);
            Open = t < 1;
            return;
        }
        if (length is not { } whole)
        {
            at += delta;
            Open = at < Still;
            Frame = Open ? new(1, 1) : default;
            return;
        }
        if (position <= at && (waited += delta) >= Late)
        {
            Press(direction: false);
            return;
        }
        if (position > at) (at, waited) = (position, 0);
        // The end of the video is black, and home comes out of that.
        double gone = Math.Clamp((at - (whole - Opens)) / Opens, 0, 1);
        Frame = new(1 - gone * gone * (3 - 2 * gone), 0);
        Open = gone < 1;
    }

    // True when the press was only for this.
    public bool Press(bool direction)
    {
        if (!Open) return false;
        if (length == null) Open = false;
        else if (ending == null) (ending, left) = (0, Frame.Cover);
        return !direction;
    }

    // Something else needs the screen.
    public void End() => Open = false;
}
