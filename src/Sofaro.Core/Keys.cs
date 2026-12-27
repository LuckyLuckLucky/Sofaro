namespace Sofaro.Core;

// What a hint is about. Which button that is depends on the controller and on the settings.
public enum HintKey { Accept, Back, Search, Details, Reset, Section, Letter, Change, Scroll, Capitals, Signs, Menu, Shelf, List, Art }

// The place of a face button. It is the same on every pad, whatever is printed on it.
public enum Face { None, Bottom, Right, Left, Top }

public static class Keys
{
    // The settings decide about controllers. A keyboard always shows its own keys.
    public static Hint Shown(ButtonSymbols symbols, Hint current) => (symbols, current) switch
    {
        (ButtonSymbols.Automatic, _) or (_, Hint.Keyboard) => current,
        (ButtonSymbols.Xbox, _) => Hint.Xbox,
        (ButtonSymbols.PlayStation, _) => Hint.PlayStation,
        _ => Hint.Neutral
    };

    public static Face FaceOf(HintKey key, PadPlan plan) => key switch
    {
        HintKey.Accept => plan.Swap ? Face.Right : Face.Bottom,
        HintKey.Back => plan.Swap ? Face.Bottom : Face.Right,
        _ => KeyOf(key, plan) switch { PadKey.X => Face.Left, PadKey.Y => Face.Top, _ => Face.None }
    };

    // The button of an action that can be moved.
    private static PadKey? KeyOf(HintKey key, PadPlan plan) => key switch
    {
        HintKey.Search or HintKey.Reset => plan.Search,
        HintKey.Details => plan.Details,
        HintKey.Art => plan.Picture,
        _ => null
    };

    // Empty for the arrows and for the face buttons of a neutral pad: they are drawn, not written.
    public static string Name(HintKey key, Hint hint, PadPlan plan)
    {
        if (hint == Hint.Keyboard)
            return key switch
            {
                HintKey.Accept => "Enter",
                HintKey.Back => "Esc",
                HintKey.Search => "F3",
                HintKey.Details => "F2",
                HintKey.Reset => "Del",
                HintKey.Section => "PgUp PgDn",
                HintKey.Menu => "Enter",
                HintKey.Shelf => "Tab",
                HintKey.List => "F4",
                HintKey.Art => "F6",
                _ => ""
            };
        bool sony = hint == Hint.PlayStation;
        if (key == HintKey.Section) return sony ? "L1 R1" : "LB RB";
        if (key == HintKey.Letter) return sony ? "L2 R2" : "LT RT";
        if (key == HintKey.Capitals) return sony ? "L2" : "LT";
        if (key == HintKey.Signs) return sony ? "R2" : "RT";
        if (KeyOf(key, plan) == PadKey.RightStick) return sony ? "R3" : "RS";
        if (KeyOf(key, plan) == PadKey.LeftStick) return sony ? "L3" : "LS";
        if (key == HintKey.List) return sony ? "Create" : "View";
        if (key is HintKey.Menu or HintKey.Shelf) return sony ? "Options" : "Menu";
        return (FaceOf(key, plan), hint) switch
        {
            (Face.None, _) or (_, Hint.Neutral) => "",
            (Face.Bottom, _) => sony ? "Cross" : "A",
            (Face.Right, _) => sony ? "Circle" : "B",
            (Face.Left, _) => sony ? "Square" : "X",
            _ => sony ? "Triangle" : "Y"
        };
    }
}
