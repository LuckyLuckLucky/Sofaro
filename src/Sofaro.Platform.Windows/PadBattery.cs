using System.Runtime.InteropServices;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>The battery of a controller that speaks XInput. For all others Windows has no answer that needs no driver of our own.</summary>
public static class PadBattery
{
    private const byte Gamepad = 0, Alkaline = 2, Rechargeable = 3;

    // Place is the number of XInput, from 0 to 3. Null: a cable, no controller, or nobody knows. Can take a moment, so call it on a worker.
    public static PadCharge? Read(int place)
    {
        try { return XInputGetBatteryInformation(place, Gamepad, out var battery) == 0 ? Of(battery.Type, battery.Level) : null; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    internal static PadCharge? Of(byte type, byte level) => type is Alkaline or Rechargeable && level <= (byte)PadCharge.Full ? (PadCharge)level : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct Battery
    {
        public byte Type, Level;
    }

    [DllImport("xinput1_4")] private static extern int XInputGetBatteryInformation(int place, byte device, out Battery battery);
}
