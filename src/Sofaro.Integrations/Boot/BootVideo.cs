using Sofaro.Core;

namespace Sofaro.Integrations.Boot;

// The start screens that come with Sofaro, beside the program like the models.
public static class BootVideo
{
    private static readonly string Root = Path.Combine(Path.GetDirectoryName(typeof(BootVideo).Assembly.Location) ?? "", "boot");

    // Seconds. Godot does not know how long a video is before it has played it.
    private static readonly Dictionary<Intro, double> Lengths = new()
    {
        [Intro.Years] = 5.6, [Intro.Lamp] = 4.4, [Intro.Cartridge] = 5.05, [Intro.Logo] = 5.05, [Intro.Colours] = 5.05, [Intro.Row] = 5.05, [Intro.Spotlight] = 3.75
    };

    // Null: this one is missing. The sound can be missing alone.
    public static (string Video, string? Sound, double Length)? Find(Intro intro)
    {
        if (!Lengths.TryGetValue(intro, out double length)) return null;
        string video = Path.Combine(Root, intro.ToString().ToLowerInvariant() + ".ogv"), sound = Path.ChangeExtension(video, ".ogg");
        return File.Exists(video) ? (video, File.Exists(sound) ? sound : null, length) : null;
    }
}
