using Sofaro.Core;

namespace Sofaro.Shell;

// One page of Sofaro: what its buttons do and what it tells. The classes named Home, Details or ...Screen only paint.
// A new page is one file here and one line in Main where the pages are added.
// Its buttons stand in Core/Buttons.cs. A page that opens over another one (desk.Layer) has the buttons of that one and needs only its file.
internal interface IScreen
{
    // One press, or one repeat of a direction. False: the page has no use for it, so A starts the game.
    bool Input(Commands command, long at);

    // Before the presses of a frame, for a page that reads the held buttons itself.
    void Read(Buttons held, long at) { }

    // After the presses of a frame.
    void Tick() { }

    (HintKey Key, string Label)[]? Hints => null;

    // A page that is a list of rows, painted like the settings.
    SettingsView? Rows => null;

    // It stands in the room with its light, see ListRoom.
    bool InRoom => Rows is { Licences: false };

    // Something of its own stands in the room, so home draws no cases into it. Every page that calls ShowStage says this.
    bool HasObject => InRoom;

    // What its rows are about, to stand beside them. Null: the page below knows it, or it is the selected game.
    StageItem? Subject => null;

    // Its rows need the whole width.
    bool Wide => false;

    // The line for screen.csv.
    string Trace { get; }

    // It lies over the games: nothing behind it moves, and it closes when a game starts.
    bool Covers => false;

    // It asks something that must not be missed, or works on something. The screensaver never covers that.
    bool Asks => false;

    // A controller came or went. What was held is not held any more.
    void Interrupt() { }

    void Open() { }
    void Close() { }
}
