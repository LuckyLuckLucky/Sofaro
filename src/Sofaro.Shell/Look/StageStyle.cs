using Godot;

namespace Sofaro.Shell;

internal static partial class Look
{
    // The largest a model may be. The text at the left needs the other half of the picture.
    internal const float ModelHeight = 1.42f, ModelWidth = 1.5f, ModelBright = .42f;
    // The lamp behind the cases is strong and coloured, which only their edges show. The flat top of a console would be painted with it,
    // and a white one would have no lines any more. The lamp in front is weaker for the same reason.
    internal const float StageRimPower = .05f, StageKey = .8f, StageRimMix = .8f, StageGloss = .25f, StageAmbientMix = .85f;
    // A console that is black on average is lifted a little, or nobody sees it in the black room. A flat one lies right under the lamps.
    internal const float ModelDark = .08f, ModelLift = .30f;
    internal const float LitPower = .7f;
    internal const float ModelNarrowTurn = -42; // One that stands on its edge shows its side as well.
    // Higher than for the cases: a console lies there as on a table, and its top has to be seen.
    internal static readonly Vector3 StageEye = new(0, 1.7f, 5.3f), StageTarget = new(0, .58f, 0);
    // From up there much of the floor is seen. The light on the wall is reflected in it, or it would end behind the console at a hard line.
    internal const float StageGlowMirror = 1.6f;
    internal static readonly Vector3 StagePlace = new(1.02f, 0, .3f), StageCase = new(-.14f, 0, .25f);
    // Beside the rows of a list: a little smaller and further to the right, so that the widest console keeps clear of them.
    internal const float AsideSize = .84f, AsideShift = .12f;
    internal static readonly Vector3 StageLamps = StagePlace - Selected + new Vector3(0, 0, .15f);
    // Degrees, seconds, and how far it comes from the side.
    internal const float StageTurn = -24, StageSwing = 20, StageSpeed = .42f, StageSeconds = .42f, StageSlide = .55f;
    // The own objects of the main menu.
    internal static readonly Color StageDark = new(.105f, .105f, .12f), StageTrim = new(.05f, .05f, .06f), StageLight = new(.56f, .56f, .60f), StageMetal = new(.40f, .41f, .45f),
        StageFan = new(.16f, .17f, .20f), StageFanInner = new(.08f, .085f, .10f), StageGlass = new(.17f, .18f, .22f), StageCartridge = new(.24f, .25f, .28f),
        StageBoard = new(.03f, .16f, .15f), StageLid = new(.52f, .53f, .57f), StageContact = new(.72f, .58f, .25f);
    internal const int WorldTitle = 112, WorldTab = 28, WorldTabGap = 38, WorldLine = 4, WorldLineGap = 26, WorldButtonLeast = 330;
}
