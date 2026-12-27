namespace Sofaro.Core;

/// <summary>Keys and passwords of the player, kept by the operating system. A value is read when it is used and goes nowhere
/// but to its own service: never into a file, a log or a message.</summary>
public interface ISecretStore
{
    // Null when there is none, or when it cannot be read.
    string? Read(string name);
    void Write(string name, string value);
    bool Delete(string name);
}

// The names Sofaro knows. Each belongs to one service.
public static class SecretNames
{
    public const string IgdbClientId = "IgdbClientId", IgdbClientSecret = "IgdbClientSecret";
    // The id and the user name are no keys, but they say who the player is, so they are kept like one.
    public const string SteamApiKey = "SteamApiKey", SteamId64 = "SteamId64";
    public const string RetroAchievementsUser = "RetroAchievementsUser", RetroAchievementsApiKey = "RetroAchievementsApiKey";
    public const string SteamGridDbKey = "SteamGridDbKey";
}
