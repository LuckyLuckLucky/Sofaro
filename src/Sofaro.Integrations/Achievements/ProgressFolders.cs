namespace Sofaro.Integrations.Achievements;

// Folders in which games without a store keep a folder per app id. Sources: the default folders of gbe_fork and Goldberg
// (their own documentation), of Achievement Watcher (its wiki) and of Achievements by PSerban93 (its documentation).
public static class ProgressFolders
{
    internal const string Renameable = "GSE Saves", OnlineFix = "OnlineFix";

    // The folder for application data of the player and the public documents folder.
    public static string[] Usual(string applicationData, string publicDocuments) =>
    [
        Path.Combine(applicationData, Renameable),
        Path.Combine(applicationData, "Goldberg SteamEmu Saves"),
        Path.Combine(applicationData, "EMPRESS"),
        Path.Combine(applicationData, "Steam", "CODEX"),
        Path.Combine(publicDocuments, "EMPRESS"),
        Path.Combine(publicDocuments, "Steam", "CODEX"),
        Path.Combine(publicDocuments, "Steam", "RUNE"),
        Path.Combine(publicDocuments, OnlineFix)
    ];

    // Where the progress of one app can lie inside such a folder.
    internal static string[] Files(string id) =>
    [
        Path.Combine(id, "achievements.json"),
        Path.Combine(id, "remote", "achievements.json"),
        Path.Combine(id, "remote", id, "achievements.json"),
        Path.Combine(id, "achievements.ini"),
        Path.Combine(id, "Stats", "Achievements.ini")
    ];
}
