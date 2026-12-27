namespace Sofaro.Core;

/// <summary>Where a running Minecraft (Java) has its settings and its mods. It says so when it is started, but every launcher in its own way.</summary>
public static class MinecraftFolder
{
    // Mods that play it with a controller from the inside: with ours as well everything would happen twice.
    private static readonly string[] Pads = ["controlify", "midnightcontrols", "controllable"];
    // Races against others online, with rules of their own.
    private static readonly string[] Races = ["mcsrranked", "mcsr-ranked", "ranked"];

    /// <summary>Whether a Java that was started like this is Minecraft. Every launcher names one of its libraries or its main class.</summary>
    public static bool Is(string commandLine) => commandLine.Contains("minecraft", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folders it can be, the best first. The launcher of Minecraft and Modrinth name it, Prism and MultiMC only the place of its libraries.</summary>
    public static IEnumerable<string> Of(string commandLine)
    {
        if (After(commandLine, "--gameDir ") is { } named) yield return named;
        if (After(commandLine, "-Djava.library.path=") is { } libraries && Path.GetDirectoryName(libraries.TrimEnd('\\', '/')) is { Length: > 0 } instance)
            foreach (var name in new[] { "minecraft", ".minecraft" }) yield return Path.Combine(instance, name);
    }

    /// <summary>Whether Sofaro has to stay out of it because of one of these mods. Files are those of its folder "mods". A mod that is switched off ends with .disabled.</summary>
    public static bool StaysOut(IEnumerable<string> files) => files.Select(file => Path.GetFileName(file)).Any(name =>
        name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && Pads.Concat(Races).Any(one => name.Contains(one, StringComparison.OrdinalIgnoreCase)));

    // The value behind a name: up to the next quotation mark when it stands in some, otherwise up to the next space.
    private static string? After(string line, string name)
    {
        int at = line.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        // "-Dname=value with spaces" has its mark before the name.
        bool around = at > 0 && line[at - 1] == '"';
        var rest = line[(at + name.Length)..].TrimStart();
        if (rest.StartsWith('"')) (around, rest) = (true, rest[1..]);
        int end = rest.IndexOf(around ? '"' : ' ');
        var value = end < 0 ? rest : rest[..end];
        return value.Length > 0 && Path.IsPathFullyQualified(value) ? value : null;
    }
}
