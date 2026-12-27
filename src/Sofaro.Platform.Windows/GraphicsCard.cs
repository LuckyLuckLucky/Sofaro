using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Sofaro.Platform.Windows;

public static class GraphicsCard
{
    // Every graphics card with the version of its driver, as one text to compare. From the registry, because Godot's own question
    // goes through a slow service of Windows. An empty text means unknown, and unknown is the same as unknown.
    [SupportedOSPlatform("windows")]
    public static string Names()
    {
        List<string> found = [];
        try
        {
            // The class of all display adapters. Each card has a subkey with four digits.
            using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in all?.GetSubKeyNames() ?? [])
            {
                if (name.Length != 4 || !name.All(char.IsAsciiDigit)) continue;
                using var card = all!.OpenSubKey(name);
                if (card?.GetValue("DriverDesc") is string text) found.Add($"{text} {card.GetValue("DriverVersion")}");
            }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return string.Join(", ", found.Order(StringComparer.Ordinal));
    }
}
