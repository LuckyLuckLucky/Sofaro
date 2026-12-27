using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Sofaro.Platform.Windows;

// Folders for saves that an emulator keeps in the registry. The names are those of save-places.json.
public static class SaveVariables
{
    // Null when the emulator says nothing, or when the name is not one of these.
    [SupportedOSPlatform("windows")]
    public static string? Find(string name) => name switch
    {
        "DOLPHIN_LOCAL" => Dolphin("LocalUserConfig") is { } local && local is not ("" or "0") ? local : null,
        "DOLPHIN_USER" => Dolphin("UserConfigPath") is { Length: > 0 } folder && Path.IsPathFullyQualified(folder) ? folder : null,
        _ => null
    };

    [SupportedOSPlatform("windows")]
    private static string? Dolphin(string value) => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Dolphin Emulator", value, null)?.ToString();
}
