namespace Sofaro.Core;

// The address that lets Steam start a game.
public static class SteamLink
{
    private const string Start = "steam://rungameid/";

    public static string To(string appId) => Start + appId;
    public static bool Is(string argument) => argument.StartsWith(Start, StringComparison.OrdinalIgnoreCase);

    // Only the number: "steam://rungameid/1/" is the same game as "steam://rungameid/1". Without one it says nothing.
    public static string? AppId(string? address)
    {
        var number = address == null || !Is(address) ? "" : string.Concat(address[Start.Length..].TakeWhile(char.IsAsciiDigit));
        return number.Length == 0 ? null : number;
    }
}
