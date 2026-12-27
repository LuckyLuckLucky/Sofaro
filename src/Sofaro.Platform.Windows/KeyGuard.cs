using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

public enum KeyAnswer { Yes, NotYet, Guard, Rights, Unknown, Mod }

/// <summary>One program of a running game. Path and Line are null when Windows does not tell them. Itself: the tracker knows that it is the game and not something the game has opened.</summary>
public sealed record RunningProgram(ProcessKey Key, string? Path, string? Line, bool Itself, bool Refuses);

/// <summary>To: only the windows of these programs may get keys. Minecraft: the folder with its options, when it is one.</summary>
public sealed record KeyVerdict(KeyAnswer Answer, ProcessKey[] To, string? Minecraft = null);

/// <summary>Whether the programs that really run may get keys from the controller, and which of them. The library knows only what was installed: a launcher can start any other game,
/// and a game can open an editor or a browser. Whatever cannot be looked at is a no.</summary>
public static class KeyGuard
{
    [SupportedOSPlatform("windows")]
    public static RunningProgram Look(ProcessKey key, bool itself)
    {
        using var process = GameProcess.Open(key.Pid, limitedOnly: true);
        return process?.Key == key ? new(key, process.Image(), process.CommandLine(), itself, KeySender.Refuses(key)) : new(key, null, null, itself, true);
    }

    /// <summary>Asked for a game whose places in the library have no guard, that is looked at before. Minecraft: the player has chosen its keys.</summary>
    public static KeyVerdict Judge(bool minecraft, Game game, RunningProgram[] live, CancellationToken stop = default)
    {
        static KeyVerdict No(KeyAnswer why) => new(why, []);
        List<ProcessKey> to = [];
        string? folder = null;
        bool found = false;
        foreach (var one in live)
        {
            if (one.Path is not { } path) return No(KeyAnswer.Unknown);
            if (one.Refuses) return No(KeyAnswer.Rights);
            var name = Path.GetFileNameWithoutExtension(path);
            if (AntiCheat.Named(Path.GetFileName(path))) return No(KeyAnswer.Guard);
            bool java = name.Equals("javaw", StringComparison.OrdinalIgnoreCase) || name.Equals("java", StringComparison.OrdinalIgnoreCase);
            if (java && one.Line == null) return No(KeyAnswer.Unknown);
            // Whichever kind the player has chosen: a race against others online stays one.
            bool craft = java && MinecraftFolder.Is(one.Line!);
            bool inside = WindowsGameTracker.Inside(game.InstallFolder, path) || game.RealFolder is { } real && WindowsGameTracker.Inside(real, path);
            if (!craft && !one.Itself && !inside) continue;
            // The folder of the game in the library was looked at already.
            if (!inside && AntiCheat.Perhaps(Path.GetDirectoryName(path) ?? "", stop)) return No(KeyAnswer.Guard);
            if (craft)
            {
                if (MinecraftFolder.Of(one.Line!).FirstOrDefault(Directory.Exists) is not { } place) return No(KeyAnswer.Unknown);
                try
                {
                    var mods = Path.Combine(place, "mods");
                    if (Directory.Exists(mods) && MinecraftFolder.StaysOut(Directory.EnumerateFiles(mods))) return No(KeyAnswer.Mod);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return No(KeyAnswer.Unknown); }
                (folder, found) = (place, true);
            }
            to.Add(one.Key);
        }
        // Its launcher is there, the game is not yet.
        return to.Count == 0 || minecraft && !found ? No(KeyAnswer.NotYet) : new(KeyAnswer.Yes, [.. to], folder);
    }
}
