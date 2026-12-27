namespace Sofaro.Core;

// Whether the programs for it are on this PC. Null: not looked yet.
public sealed record PhoneFacts(bool Steam, bool Sunshine);

/// <summary>The page "On the phone": how to play on a phone, a tablet or another television with programs of others. It only explains and says what is
/// there. Sofaro installs nothing, opens nothing to the network and changes nothing in them. Painted like the settings.</summary>
public sealed class PhoneMenu
{
    private readonly Settings settings; // The screen of the settings paints this too.
    private PhoneFacts? facts;
    private int way, row;

    public SettingsView View { get; private set; }

    public PhoneMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    public void Take(PhoneFacts found)
    {
        facts = found;
        View = Build();
    }

    public void Move(int step) => Select(way, Math.Clamp(row + step, 0, View.Lines.Length - 1));
    public void Section(int step) => Select(Math.Clamp(way + step, 0, 1), 0);

    private void Select(int inside, int at)
    {
        if ((inside, at) == (way, row)) return;
        (way, row) = (inside, inside == way ? at : 0);
        View = Build();
    }

    private static string There(bool? there) => there switch { null => "", true => Say.It("It is here"), false => Say.It("Not found") };

    private SettingsLine[] Steam() =>
    [
        new(Say.It("Steam on this PC"), There(facts?.Steam), Say.It("The way for everybody who has Steam already. Your phone and this PC use the same Steam account and the same network at home.")),
        new(Say.It("1. The app"), "Steam Link", Say.It("Load \"Steam Link\" from the store of your phone. It is free and made by Valve.")),
        new(Say.It("2. Sofaro in Steam"), "", Say.It("In Steam on this PC: \"Add a Game\", then \"Add a Non-Steam Game\", and choose Sofaro.")),
        new(Say.It("3. Connect"), "", Say.It("Open the app on the phone, choose this PC and type the number it shows into Steam. Connect a controller to the phone, or use the buttons on its screen.")),
        new(Say.It("4. Play"), "", Say.It("Start Sofaro from your Steam library on the phone. Everything you start in it is seen on the phone too.")),
        new(Say.It("Steam comes to the front"), "", Say.It("Steam can put itself in front after a game. Sofaro then comes back by itself, twice at most, and not when you have pressed something.")),
        new(Say.It("A button does two things"), "", Say.It("Steam can pass the controller on in its own way too. In Steam, open the controller settings of Sofaro and switch Steam Input off."))
    ];

    private SettingsLine[] Moonlight() =>
    [
        new(Say.It("Sunshine on this PC"), There(facts?.Sunshine), Say.It("The way without any account. Two free programs of others: Sunshine sends the picture from this PC, Moonlight shows it on the phone.")),
        new(Say.It("1. Sunshine"), "", Say.It("Load it from github.com/LizardByte/Sunshine. Windows asks for administrator rights, because it runs in the background and opens the firewall for your network. Sofaro does not install it.")),
        new(Say.It("2. The controller"), "", Say.It("For a controller on the phone Sunshine needs a driver called ViGEmBus. Its own page says how it is installed.")),
        new(Say.It("3. The app"), "Moonlight", Say.It("Load \"Moonlight Game Streaming\" from the store of your phone. It is free.")),
        new(Say.It("4. Connect"), "", Say.It("The phone has to be in the same network. Choose this PC in Moonlight. It shows a number with four digits, and you type that into the page of Sunshine, under \"PIN\".")),
        new(Say.It("5. Play"), "", Say.It("Choose \"Desktop\" in Moonlight and open Sofaro. Or add Sofaro in Sunshine under \"Applications\", then it starts by itself."))
    ];

    private SettingsView Build() => new(way, way == 0 ? Steam() : Moonlight(), row, settings, false, [(HintKey.Back, Say.It("Back")), (HintKey.Section, Say.It("Section"))])
    { Heading = Say.It("On the phone"), Back = Say.It("Settings"), Groups = ["Steam Link", "Moonlight"] };
}
