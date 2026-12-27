using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// The volume of the standard output, the one the volume keys change (IAudioEndpointVolume).
// It is looked up anew for every call, because the player can plug in headphones at any time.
[SupportedOSPlatform("windows")]
public sealed class WindowsVolume : IVolume
{
    public Volume? Read() => With((endpoint, id) => Current(endpoint, id));

    public Volume? Set(Volume wanted) => With((endpoint, id) =>
    {
        // Another output by now. Show its value instead of giving it the one of the old output.
        if (id != wanted.Device || Current(endpoint, id) is not { } before) return Current(endpoint, id);
        var none = Guid.Empty;
        if (before.Percent != wanted.Percent) endpoint.SetMasterVolumeLevelScalar(Math.Clamp(wanted.Percent, 0, 100) / 100f, ref none);
        if (before.Muted != wanted.Muted) endpoint.SetMute(wanted.Muted, ref none);
        return Current(endpoint, id);
    });

    private static Volume? Current(IAudioEndpointVolume endpoint, string id) =>
        endpoint.GetMasterVolumeLevelScalar(out float level) == 0 && endpoint.GetMute(out bool muted) == 0 && level is >= 0 and <= 1
            ? new((int)Math.Round(level * 100), muted, id) : null;

    private static Volume? With(Func<IAudioEndpointVolume, string, Volume?> work)
    {
        object? devices = null, endpoint = null;
        IMMDevice? device = null;
        try
        {
            devices = new MMDeviceEnumerator();
            // eRender and eMultimedia, all contexts. An error code here means there is no output.
            if (((IMMDeviceEnumerator)devices).GetDefaultAudioEndpoint(0, 1, out device) != 0 || device.GetId(out var id) != 0) return null;
            var kind = typeof(IAudioEndpointVolume).GUID;
            return device.Activate(ref kind, 0x17, 0, out endpoint) == 0 ? work((IAudioEndpointVolume)endpoint, id) : null;
        }
        // The device can vanish between two calls, and a PC without the audio service has no such object.
        catch (Exception error) when (error is COMException or InvalidCastException) { return null; }
        finally
        {
            foreach (var item in new[] { endpoint, device, devices })
                if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    // The methods stand in the order of the header. Those not used here only keep their place.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid kind, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
        void OpenPropertyStore();
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
