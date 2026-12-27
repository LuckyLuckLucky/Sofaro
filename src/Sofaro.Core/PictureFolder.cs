namespace Sofaro.Core;

// The folder for the screenshots of one game, by its title. Windows does not allow every sign, no dot at the end and some old names not at all.
public static class PictureFolder
{
    private const int Longest = 80;
    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    public static string Of(string title)
    {
        // "Zelda: Majora" is "Zelda - Majora", everything else that is not allowed is left out.
        var name = string.Concat(title.Replace(": ", " - ").Where(c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c)));
        if (name.Length > Longest) name = name[..(char.IsHighSurrogate(name[Longest - 1]) ? Longest - 1 : Longest)];
        name = name.Trim().TrimEnd('.', ' ');
        return name.Length == 0 || Devices.Contains(name.Split('.')[0].TrimEnd()) ? "Game " + name : name;
    }
}
