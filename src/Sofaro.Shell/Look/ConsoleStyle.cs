using Godot;

namespace Sofaro.Shell;

// The colours of our own consoles. A class of its own, because its black and white are darker than those of the text.
internal static class ConsoleLook
{
    internal static readonly Color Black = new(.085f, .085f, .095f), Coal = new(.13f, .13f, .145f), Deep = new(.03f, .03f, .035f), Grey = new(.30f, .30f, .33f),
        Silver = new(.38f, .39f, .42f), White = new(.46f, .46f, .455f), Red = new(.62f, .09f, .08f), Orange = new(.80f, .30f, .10f), Blue = new(.10f, .42f, .66f),
        Yellow = new(.72f, .52f, .08f), Green = new(.10f, .44f, .16f);

    internal static readonly Color PocketGrey = new(.34f, .36f, .40f), PocketBlue = new(.10f, .20f, .44f), SwanViolet = new(.36f, .12f, .50f), AmigaShell = new(.46f, .44f, .39f),
        AmigaKey = new(.50f, .48f, .44f), AmigaSide = new(.36f, .35f, .33f), MsxSide = new(.36f, .10f, .09f), BreadShell = new(.36f, .31f, .24f),
        BreadKey = new(.13f, .10f, .085f), BreadSide = new(.26f, .23f, .19f), FoldShell = new(.05f, .36f, .44f), FoldInside = new(.10f, .10f, .115f),
        FoldGlass = new(.10f, .15f, .19f), VentDark = new(.03f, .12f, .04f), VentLight = new(.14f, .70f, .18f), AdvanceShell = new(.20f, .15f, .42f),
        VisorRed = new(.56f, .05f, .06f), VisorGlass = new(.34f, .02f, .03f), WoodLight = new(.34f, .16f, .06f), WoodDark = new(.20f, .085f, .03f),
        DiscBrown = new(.17f, .095f, .055f), DiscGold = new(.62f, .44f, .16f), RubberKey = new(.36f, .39f, .44f), CabinetSide = new(.42f, .05f, .07f),
        CabinetInside = new(.07f, .07f, .085f), CabinetSign = new(.86f, .72f, .40f), CabinetPanel = new(.10f, .10f, .13f);
}
