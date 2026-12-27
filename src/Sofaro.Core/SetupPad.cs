namespace Sofaro.Core;

/// <summary>The controller that "Set up" writes into the emulators. Each driver numbers the buttons of a PlayStation controller in another way and calls it by another name,
/// so with what fits one for Xbox no button does anything on it.</summary>
public enum SetupPad { Xbox, PlayStation4, PlayStation5, PlayStation5Edge }

public static class SetupPads
{
    // The numbers under which Windows knows a controller. Everything that is not from Sony counts as one for Xbox: most of them say so themselves.
    private const int Sony = 0x054c, DualSense = 0x0ce6, DualSenseEdge = 0x0df2;

    public static SetupPad Of(int vendor, int product) => vendor != Sony ? SetupPad.Xbox : product switch { DualSense => SetupPad.PlayStation5, DualSenseEdge => SetupPad.PlayStation5Edge, _ => SetupPad.PlayStation4 };
}
