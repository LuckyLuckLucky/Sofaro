using Sofaro.Core;
using Sofaro.Integrations.Achievements;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Igdb;

namespace Sofaro.Integrations.Lookup;

// Asks a service once whether it accepts the key of the player. Each key goes to its own service and to nobody else.
public static class KeyCheck
{
    // A new client each time, so nothing that was refused or slept before counts.
    public static Task<KeyState> Ask(KeyService service, HttpClient http, TimeProvider clock, ISecretStore secrets, string profile, CancellationToken stop) => service switch
    {
        KeyService.SteamGridDb => new GridClient(http, clock, secrets).Check(stop),
        KeyService.Igdb => new IgdbClient(http, clock, secrets).Check(stop),
        KeyService.RetroAchievements => new RetroClient(http, clock, secrets, profile).Check(stop),
        _ => new SteamProgress(http, null!, clock, secrets).Check(stop) // It keeps nothing.
    };
}
