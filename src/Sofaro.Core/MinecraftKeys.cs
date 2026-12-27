namespace Sofaro.Core;

/// <summary>The keys as they are set in Minecraft (Java), out of the lines of its options.txt: "key_key.attack:key.mouse.left". The name of the action is the one of the game,
/// "key.attack", and the key is one of PcKeys. What Sofaro cannot send is left out.</summary>
public static class MinecraftKeys
{
    public static IReadOnlyDictionary<string, string> Read(IEnumerable<string> lines)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines)
            if (line.StartsWith("key_", StringComparison.Ordinal) && line.IndexOf(':') is > 4 and var at && KeyOf(line[(at + 1)..].Trim()) is { } key) keys[line[4..at]] = key;
        return keys;
    }

    private static string? KeyOf(string name)
    {
        string id = name switch
        {
            "key.mouse.left" => "mouse1", "key.mouse.right" => "mouse2", "key.mouse.middle" => "mouse3",
            "key.keyboard.left.shift" => "shift", "key.keyboard.left.control" => "ctrl", "key.keyboard.left.alt" => "alt",
            "key.keyboard.escape" => "esc", "key.keyboard.backspace" => "back", "key.keyboard.caps.lock" => "caps",
            _ => name.StartsWith("key.keyboard.", StringComparison.Ordinal) ? name["key.keyboard.".Length..] : ""
        };
        return PcKeys.Of(id) is { Mouse: <= 3 } ? id : null;
    }
}
