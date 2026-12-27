using System.Globalization;

namespace Sofaro.Integrations.Emulation;

/// <summary>How each emulator calls the language of its console. Without it they all speak English, whatever Windows speaks. Null: that console does not know the language, so it stays as it is.
/// English is what they begin with, so there is nothing to change for it.</summary>
/// <remarks>Looked up in December 2026: cellSysutil.h and .cpp of RPCS3, CemuConfig.h of Cemu, GameCubePane.cpp of Dolphin. The numbers of the PS Vita are those of the PlayStation 3.</remarks>
internal static class ConsoleLanguage
{
    private static string Of(CultureInfo culture) => culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? IsTraditional(culture) ? "zh-Hant" : "zh-Hans"
        : culture.Name.Equals("pt-BR", StringComparison.OrdinalIgnoreCase) ? "pt-BR" : culture.TwoLetterISOLanguageName is "nb" or "nn" or "no" ? "no" : culture.TwoLetterISOLanguageName;

    private static bool IsTraditional(CultureInfo culture) => culture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase) || culture.Name.Split('-')[^1].ToUpperInvariant() is "TW" or "HK" or "MO";

    public static string? PlayStation3(CultureInfo culture) => Of(culture) switch
    {
        "ja" => "Japanese", "fr" => "French", "es" => "Spanish", "de" => "German", "it" => "Italian", "nl" => "Dutch", "pt" => "Portuguese (Portugal)", "pt-BR" => "Portuguese (Brazil)", "ru" => "Russian",
        "ko" => "Korean", "zh-Hant" => "Chinese (Traditional)", "zh-Hans" => "Chinese (Simplified)", "fi" => "Finnish", "sv" => "Swedish", "da" => "Danish", "no" => "Norwegian", "pl" => "Polish", "tr" => "Turkish", _ => null
    };

    public static string? Vita(CultureInfo culture) => Of(culture) switch
    {
        "ja" => "0", "fr" => "2", "es" => "3", "de" => "4", "it" => "5", "nl" => "6", "pt" => "7", "ru" => "8", "ko" => "9", "zh-Hant" => "10", "zh-Hans" => "11", "fi" => "12", "sv" => "13", "da" => "14", "no" => "15", "pl" => "16",
        "pt-BR" => "17", "tr" => "19", _ => null
    };

    public static string? WiiU(CultureInfo culture) => Of(culture) switch
    {
        "ja" => "0", "fr" => "2", "de" => "3", "it" => "4", "es" => "5", "zh-Hans" => "6", "ko" => "7", "nl" => "8", "pt" or "pt-BR" => "9", "ru" => "10", "zh-Hant" => "11", _ => null
    };

    // Only the console of Europe had a choice, so a game from America stays English.
    public static string? GameCube(CultureInfo culture) => Of(culture) switch { "de" => "1", "fr" => "2", "es" => "3", "it" => "4", "nl" => "5", _ => null };

    public static string? Switch(CultureInfo culture) => Of(culture) switch
    {
        "ja" => "Japanese", "fr" => "French", "de" => "German", "it" => "Italian", "es" => "Spanish", "ko" => "Korean", "nl" => "Dutch", "pt" or "pt-BR" => "Portuguese", "ru" => "Russian", "zh-Hant" => "Taiwanese", "zh-Hans" => "Chinese", _ => null
    };
}
