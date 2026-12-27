namespace Sofaro.Core;

// The buttons that can be given another meaning. A and B can only change places, and Menu and View belong to the shortcut between game and
// Sofaro. So whatever the player chooses, there is always a way back into the settings.
public enum PadKey { X, Y, RightStick, LeftStick }

public enum PadAction { Details, Search, Picture }

// Which button does what. Details is also the options of a game and the space of the keyboard on the screen, Search also "reset" and "delete".
public sealed record PadPlan(bool Swap = false, PadKey Details = PadKey.Y, PadKey Search = PadKey.X, PadKey Picture = PadKey.RightStick)
{
    public static implicit operator PadPlan(bool swap) => new(swap);

    public PadKey Of(PadAction action) => action switch { PadAction.Details => Details, PadAction.Search => Search, _ => Picture };

    // Two actions never share a button: the one that had it gets the free one.
    public PadPlan With(PadAction action, PadKey key)
    {
        var old = Of(action);
        PadKey Next(PadAction one) => one == action ? key : Of(one) == key ? old : Of(one);
        return this with { Details = Next(PadAction.Details), Search = Next(PadAction.Search), Picture = Next(PadAction.Picture) };
    }

    // A file can say anything. Two actions on one button would leave one of them without any.
    public bool Whole => new[] { Details, Search, Picture }.All(Enum.IsDefined) && Details != Search && Search != Picture && Picture != Details;
}
