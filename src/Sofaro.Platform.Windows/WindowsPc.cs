using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>Resolution, HDR and the sound output of this PC, after Lumen 1.5 (SystemTweaks.cs). It really changes them, so only the program of the
/// player makes one, never a test (PcForGame). Slow, so on a worker.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPc : IPcState
{
    public string Place(string what) => what == PcForGame.Hdr && Target(null) is { } target ? PathOf(target) : "";

    public string? Get(string what, string place) => what switch { PcForGame.Screen => Current(), PcForGame.Hdr => Hdr(place) is { } on ? on ? "on" : "off" : null, PcForGame.Sound => Sound(), _ => null };

    public bool Set(string what, string place, string value) => what switch
    {
        PcForGame.Screen => SetScreen(value) && Settled(what, place, value),
        PcForGame.Hdr => value is "on" or "off" && SetHdr(place, value == "on") && Settled(what, place, value),
        PcForGame.Sound => SetSound(value),
        _ => false
    };

    // Windows says yes at once, and the screen needs a moment. Always true: what it says in the end is read by the one who asked.
    private bool Settled(string what, string place, string value)
    {
        for (int i = 0; i < 40 && Get(what, place) != value; i++) Thread.Sleep(50);
        return true;
    }

    public bool Has(string what, string place, string value) => what switch
    {
        PcForGame.Screen => Modes().Any(mode => Text(mode) == value),
        PcForGame.Hdr => value is "on" or "off" && Hdr(place) != null,
        PcForGame.Sound => Outputs().Any(one => one.Value == value),
        _ => false
    };

    public (string Value, string Name)[] Choices(string what) => what switch
    {
        PcForGame.Screen => Offered(Modes()),
        PcForGame.Hdr => Hdr(Place(what)) == null ? [] : [("on", "On"), ("off", "Off")],
        PcForGame.Sound => Outputs(),
        _ => []
    };

    // The screen. A value is "1920x1080@60".

    private const int Now = -1, WidthField = 0x80000, HeightField = 0x100000, RateField = 0x400000, Temporary = 4;

    private static Mode Empty() => new() { Size = (short)Marshal.SizeOf<Mode>() };
    private static string Text(in Mode mode) => Text((mode.Width, mode.Height, mode.Rate));
    private static string Text((int Width, int Height, int Rate) mode) => string.Create(CultureInfo.InvariantCulture, $"{mode.Width}x{mode.Height}@{mode.Rate}");

    private static string? Current()
    {
        var mode = Empty();
        return EnumDisplaySettingsW(null, Now, ref mode) ? Text(mode) : null;
    }

    // All that the screen can do.
    private static HashSet<(int Width, int Height, int Rate)> Modes()
    {
        HashSet<(int Width, int Height, int Rate)> found = [];
        var mode = Empty();
        for (int i = 0; EnumDisplaySettingsW(null, i, ref mode); i++) if (mode.Bits == 32) found.Add((mode.Width, mode.Height, mode.Rate));
        return found;
    }

    // A screen can have more than two hundred, and the player goes through them one by one. So only sizes in the form of the screen or of a
    // television, and of each the fastest, 120 and 60 Hz.
    internal static (string Value, string Name)[] Offered(IReadOnlyCollection<(int Width, int Height, int Rate)> modes)
    {
        if (modes.Count == 0) return [];
        var largest = modes.MaxBy(one => (long)one.Width * one.Height);
        bool Form(int width, int height, double other) => Math.Abs((double)width / height - other) < .02;
        return [.. modes.Where(one => one.Height >= 720 && one.Width >= 1280 && (Form(one.Width, one.Height, 16 / 9d) || Form(one.Width, one.Height, (double)largest.Width / largest.Height)))
            .GroupBy(one => (one.Width, one.Height)).OrderByDescending(size => (long)size.Key.Width * size.Key.Height)
            .SelectMany(size => size.Where(one => one.Rate is 60 or 120 || one.Rate == size.Max(other => other.Rate)).OrderByDescending(one => one.Rate))
            .Select(one => (Text(one), string.Create(CultureInfo.InvariantCulture, $"{one.Width} × {one.Height}, {one.Rate} Hz")))];
    }

    // Not written into Windows: when Sofaro ends in any way, Windows itself takes it back.
    private static bool SetScreen(string value)
    {
        if (value.Split('x', '@') is not [var w, var h, var r] || !int.TryParse(w, CultureInfo.InvariantCulture, out int width) || !int.TryParse(h, CultureInfo.InvariantCulture, out int height) ||
            !int.TryParse(r, CultureInfo.InvariantCulture, out int rate)) return false;
        // Only what the screen says it can do. Any other mode could leave it black.
        if (!Modes().Contains((width, height, rate))) return false;
        var mode = Empty();
        if (!EnumDisplaySettingsW(null, Now, ref mode)) return false;
        (mode.Width, mode.Height, mode.Rate) = (width, height, rate);
        mode.Fields |= WidthField | HeightField | RateField;
        return ChangeDisplaySettingsExW(null, ref mode, 0, Temporary, 0) == 0;
    }

    // HDR of the main screen, the one whose resolution is changed as well. Another screen may have it otherwise, and stays as it is. When the
    // television goes off during the game, another one is the main screen, so the way back asks for the one it was.

    private const int ActivePaths = 2, PathSize = 72, ModeSize = 64, GetName = 2, GetColour = 9, SetColour = 10, GetHdr = 15, SetHdrState = 16;

    // Null: the main one.
    private static byte[]? Target(string? place)
    {
        if (GetDisplayConfigBufferSizes(ActivePaths, out uint paths, out uint modes) != 0) return null;
        byte[] all = new byte[paths * PathSize], other = new byte[modes * ModeSize];
        if (QueryDisplayConfig(ActivePaths, ref paths, all, ref modes, other, 0) != 0) return null;
        if (place == null) return Main(all.AsSpan(0, (int)paths * PathSize), other.AsSpan(0, (int)modes * ModeSize));
        return Enumerable.Range(0, (int)paths).Select(at => all.AsSpan(at * PathSize + 20, 12).ToArray()).FirstOrDefault(target => PathOf(target) == place);
    }

    // The adapter and the number of the screen whose picture begins at 0, 0. A path names its source first, with the place of its mode at 12.
    internal static byte[]? Main(ReadOnlySpan<byte> paths, ReadOnlySpan<byte> modes)
    {
        for (int at = 0; at + PathSize <= paths.Length; at += PathSize)
        {
            uint mode = BinaryPrimitives.ReadUInt32LittleEndian(paths[(at + 12)..]);
            if (mode >= modes.Length / ModeSize) continue;
            var place = modes.Slice((int)mode * ModeSize + 28, 8);
            if (BinaryPrimitives.ReadInt64LittleEndian(place) == 0) return paths.Slice(at + 20, 12).ToArray();
        }
        return null;
    }

    private static byte[] Packet(int kind, int size, byte[] target)
    {
        var packet = new byte[size];
        BinaryPrimitives.WriteInt32LittleEndian(packet, kind);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), size);
        target.CopyTo(packet, 8);
        return packet;
    }

    // The path of the monitor stays the same after a restart, its number does not. Empty: Windows does not say.
    private static string PathOf(byte[] target)
    {
        var packet = Packet(GetName, 420, target);
        return DisplayConfigGetDeviceInfo(packet) != 0 ? "" : MemoryMarshal.Cast<byte, char>(packet.AsSpan(164, 256)) is var text && text.IndexOf('\0') is >= 0 and var end ? text[..end].ToString() : "";
    }

    private static uint? Ask(int kind, int size, byte[] target)
    {
        var packet = Packet(kind, size, target);
        return DisplayConfigGetDeviceInfo(packet) == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(20)) : null;
    }

    // Windows 11 24H2 has a question of its own for HDR. The old one also says yes for the wide colours of a screen without HDR.
    private static (bool On, bool New)? State(byte[] target) =>
        Ask(GetHdr, 36, target) is { } fresh ? (fresh & 0x10) != 0 ? ((fresh & 0x20) != 0, true) : null
        : Ask(GetColour, 32, target) is { } old && (old & 1) != 0 ? ((old & 2) != 0, false) : null;

    private static bool? Hdr(string place) => Target(place) is { } target ? State(target)?.On : null;

    private static bool SetHdr(string place, bool on)
    {
        if (Target(place) is not { } target || State(target) is not { } state) return false;
        var packet = Packet(state.New ? SetHdrState : SetColour, 24, target);
        packet[20] = on ? (byte)1 : (byte)0;
        return DisplayConfigSetDeviceInfo(packet) == 0;
    }

    // The sound output that Windows uses when a program names none. A value is the id of the device.

    private static string? Sound()
    {
        try { return ((IDevices)new Devices()).GetDefaultAudioEndpoint(0, 1, out var device) == 0 && device.GetId(out var id) == 0 ? id : null; }
        catch (COMException) { return null; }
    }

    private static (string Value, string Name)[] Outputs()
    {
        try
        {
            if (((IDevices)new Devices()).EnumAudioEndpoints(0, 1, out var all) != 0 || all.GetCount(out int count) != 0) return [];
            var name = new Key { Format = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
            List<(string, string)> found = [];
            for (int i = 0; i < count; i++)
            {
                if (all.Item(i, out var device) != 0 || device.GetId(out var id) != 0) continue;
                string text = id;
                if (device.OpenPropertyStore(0, out var values) == 0 && values.GetValue(ref name, out var value) == 0)
                {
                    if (value.Kind == 31 && Marshal.PtrToStringUni(value.Text) is { Length: > 0 } shown) text = shown;
                    _ = PropVariantClear(ref value);
                }
                found.Add((id, text));
            }
            return [.. found];
        }
        catch (COMException) { return []; }
    }

    // Windows has no official way. This one is what its own settings use, and every program that switches the output uses it.
    private static bool SetSound(string id)
    {
        if (Outputs().All(one => one.Item1 != id)) return false; // The headset is not there.
        try
        {
            var policy = (IPolicy)new Policy();
            bool fine = true;
            // Role 2 is the output for calls. The player can have another one there, and it stays.
            for (int role = 0; role < 2; role++) fine &= policy.SetDefaultEndpoint(id, role) == 0;
            return fine;
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public short Version, Driver, Size, Extra;
        public int Fields, X, Y, Orientation, Output;
        public short Colour, Duplex, YResolution, TrueType, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public short Pixels;
        public int Bits, Width, Height, Flags, Rate, IcmMethod, IcmIntent, Media, Dither, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? device, int number, ref Mode mode);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string? device, ref Mode mode, nint window, int flags, nint more);
    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] byte[] paths, ref uint modeCount, [Out] byte[] modes, nint topology);
    [DllImport("user32")] private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] packet);
    [DllImport("user32")] private static extern int DisplayConfigSetDeviceInfo([In] byte[] packet);
    [DllImport("ole32")] private static extern int PropVariantClear(ref Variant value);

    [StructLayout(LayoutKind.Sequential)] private struct Key { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct Variant { [FieldOffset(0)] public short Kind; [FieldOffset(8)] public nint Text; }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class Devices;
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class Policy;
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out ICollection all); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICollection { [PreserveSig] int GetCount(out int count); [PreserveSig] int Item(int at, out IDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid id, int context, nint parameters, out nint made);
        [PreserveSig] int OpenPropertyStore(int access, out IValues values);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IValues { [PreserveSig] int GetCount(out int count); [PreserveSig] int GetAt(int at, out Key key); [PreserveSig] int GetValue(ref Key key, out Variant value); }
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicy
    {
        void Unused1(); void Unused2(); void Unused3(); void Unused4(); void Unused5(); void Unused6(); void Unused7(); void Unused8(); void Unused9(); void Unused10();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
