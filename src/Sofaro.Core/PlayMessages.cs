using System.Globalization;

namespace Sofaro.Core;

// A small message over a running game. Icon is a file on this PC.
public sealed record PlayMessage(string Head, string Title, string Text, string? Icon = null);

public static class PlayMessages
{
    private const int Many = 3;

    // One message for each, but only one for a whole crowd: a save that was loaded can bring twenty at once.
    public static PlayMessage[] Of(string game, Achievement[] earned, GameAchievements all)
    {
        var count = all.UnlockedCount is { } done && all.Total is { } total ? Say.It($"{done} of {total}") : "";
        List<PlayMessage> messages = earned.Length >= Many
            ? [new(Say.It("Achievements"), Say.It($"{earned.Length} new ones"), Join(game, count))]
            : [.. earned.Select(one => new PlayMessage(Say.It("Achievement"), one.Title, Join(one.Description, count), one.Icon))];
        if (all is { Total: > 0 and var most, UnlockedCount: { } got } && got == most && earned.Length > 0) messages.Add(new(Say.It("All of them"), game, Say.It($"All {most} achievements are done.")));
        return [.. messages];
    }

    private static string Join(params string[] parts) => string.Join(" · ", parts.Where(part => part != ""));
}
