namespace Sofaro.Core;

// The services that want a key of the player.
public enum KeyService { SteamGridDb, Igdb, RetroAchievements, Steam }

// Saved: it is there and nobody was asked yet. Half: the other part of it is missing. Refused: the service does not accept it.
// Unknown: it accepts the key, but knows nobody with that name or number. Silent: no answer. Offline: the player does not allow the internet.
// Failed: Windows did not keep it.
public enum KeyState { Saved, Half, Testing, Works, Refused, Unknown, Silent, Offline, Failed }

public enum KeyOrder { None, Type, Remove }

/// <summary>The page "Your own keys": what is there and whether its service accepts it. It never knows a key, so it can never show one.
/// Painted like the settings.</summary>
public sealed class KeysMenu
{
    // One row for each secret. A service can need two.
    public static readonly (string Secret, KeyService Service)[] All =
    [
        (SecretNames.SteamGridDbKey, KeyService.SteamGridDb),
        (SecretNames.IgdbClientId, KeyService.Igdb), (SecretNames.IgdbClientSecret, KeyService.Igdb),
        (SecretNames.RetroAchievementsUser, KeyService.RetroAchievements), (SecretNames.RetroAchievementsApiKey, KeyService.RetroAchievements),
        (SecretNames.SteamId64, KeyService.Steam), (SecretNames.SteamApiKey, KeyService.Steam)
    ];

    private readonly Settings settings; // The screen of the settings paints this too.
    private readonly Dictionary<KeyService, KeyState> states = [];
    private IReadOnlySet<string>? there;
    private int row;
    private bool sure;

    public SettingsView View { get; private set; }

    public KeysMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    public static bool Whole(KeyService service, IReadOnlySet<string> there) => All.Where(one => one.Service == service).All(one => there.Contains(one.Secret));

    // How many services have all they need, for the row in the settings.
    public static string Count(IReadOnlySet<string> there) =>
        Enum.GetValues<KeyService>().Count(service => Whole(service, there)) is > 0 and var some ? Say.It($"{some} of {Enum.GetValues<KeyService>().Length}") : Say.It("None yet");

    // What is there now, by name only. State: what became of this service. Null: nothing new about it.
    public void Take(IReadOnlySet<string> names, KeyService? service = null, KeyState state = default)
    {
        there = names;
        if (service is { } one) states[one] = state;
        View = Build();
    }

    public void Move(int step)
    {
        if (there == null) return;
        int next = Math.Clamp(row + step, 0, All.Length - 1);
        if (next == row) return;
        (row, sure) = (next, false);
        View = Build();
    }

    public (KeyOrder Order, string Secret, KeyService Service) Accept()
    {
        if (there == null) return default;
        var (order, one) = (sure ? KeyOrder.Remove : KeyOrder.Type, All[row]);
        sure = false;
        View = Build();
        return (order, one.Secret, one.Service);
    }

    // Asks first. The way back would be to get the key from the service again.
    public void Remove()
    {
        if (there?.Contains(All[row].Secret) != true) return;
        sure = true;
        View = Build();
    }

    // False: the page closes.
    public bool Back()
    {
        if (!sure) return false;
        sure = false;
        View = Build();
        return true;
    }

    public static string Name(string secret) => secret switch
    {
        SecretNames.SteamGridDbKey => Say.It("SteamGridDB key"),
        SecretNames.IgdbClientId => Say.It("IGDB client ID"),
        SecretNames.IgdbClientSecret => Say.It("IGDB client secret"),
        SecretNames.RetroAchievementsUser => Say.It("RetroAchievements user name"),
        SecretNames.RetroAchievementsApiKey => Say.It("RetroAchievements key"),
        SecretNames.SteamId64 => Say.It("Steam number"),
        _ => Say.It("Steam key")
    };

    // Where the player finds it. Also beside the keys while it is typed.
    public static string Where(string secret) => secret switch
    {
        SecretNames.SteamGridDbKey => Say.It("On steamgriddb.com, under Preferences and API."),
        SecretNames.IgdbClientId or SecretNames.IgdbClientSecret => Say.It("On dev.twitch.tv: register an application there, it shows both."),
        SecretNames.RetroAchievementsUser => Say.It("The name you log in with at retroachievements.org."),
        SecretNames.RetroAchievementsApiKey => Say.It("On retroachievements.org, in the settings of your account, called Web API Key."),
        SecretNames.SteamId64 => Say.It("The 17 digits in your Steam account details, they begin with 7656."),
        _ => Say.It("On steamcommunity.com/dev/apikey.")
    };

    private static string For(KeyService service) => service switch
    {
        KeyService.SteamGridDb => Say.It("Brings logos and large pictures for games that have none yet."),
        KeyService.Igdb => Say.It("Texts, play lengths and trailers for console games, from IGDB. It needs the ID and the secret."),
        KeyService.RetroAchievements => Say.It("Shows the achievements of your old console games. It needs the name and the key."),
        _ => Say.It("Shows your achievements on Steam. It needs the number and the key.")
    };

    private SettingsLine Line((string Secret, KeyService Service) one, int at)
    {
        bool has = there!.Contains(one.Secret);
        var state = !states.TryGetValue(one.Service, out var known) ? KeyState.Saved : known;
        if (state != KeyState.Failed && !Whole(one.Service, there)) state = KeyState.Half;
        var value = sure && at == row ? Say.It("Remove it?") : state == KeyState.Failed ? Say.It("Not saved") : !has ? Say.It("None") : state switch
        {
            KeyState.Half => Say.It("Saved, the other part is missing"),
            KeyState.Testing => Say.It("Saved, testing…"),
            KeyState.Works => Say.It("Saved, works"),
            KeyState.Refused => Say.It("Saved, not accepted"),
            KeyState.Unknown => Say.It("Saved, nobody found"),
            KeyState.Silent => Say.It("Saved, no answer"),
            _ => Say.It("Saved")
        };
        var more = state switch
        {
            KeyState.Failed => Say.It("Windows did not keep it. Try again."),
            KeyState.Refused when has => Say.It("The service does not accept it. Type it again, or get a new one."),
            KeyState.Unknown when has => Say.It("The key is right, but nobody there has this name or number."),
            KeyState.Silent when has => Say.It("The service did not answer. Sofaro tries it again when it needs it."),
            KeyState.Offline when has => Say.It("Not tested, because looking up games on the internet is off."),
            _ => ""
        };
        return new(Name(one.Secret), value, string.Join(' ', new[] { For(one.Service), Where(one.Secret), more }.Where(text => text != "")), Opens: true);
    }

    private SettingsView Build() => new(0, there == null ? [new(Say.It("Looking…"), "", "")] : [.. All.Select(Line)], row, settings, false,
        there == null ? [(HintKey.Back, Say.It("Back"))]
        : sure ? [(HintKey.Accept, Say.It("Yes, remove")), (HintKey.Back, Say.It("No"))]
        : [(HintKey.Accept, Say.It("Type")), .. there.Contains(All[row].Secret) ? [(HintKey.Reset, Say.It("Remove"))] : Array.Empty<(HintKey, string)>(), (HintKey.Back, Say.It("Back"))])
    { Heading = Say.It("Your own keys"), Back = "Settings", Groups = [Say.It("Kept by Windows")] };
}
