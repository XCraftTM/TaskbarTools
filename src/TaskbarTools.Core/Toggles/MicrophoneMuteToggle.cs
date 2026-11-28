using System.Runtime.InteropServices;

namespace TaskbarTools.Core.Toggles;

/// <summary>Standard-Mikrofon stummschalten (Core Audio, IAudioEndpointVolume). "An" = stumm.</summary>
internal sealed class MicrophoneMuteToggle : QuickToggle
{
    public override QuickToggleKind Kind => QuickToggleKind.MicrophoneMute;

    public override string Name => "Mikrofon stumm";

    public override string Description => "Standard-Mikrofon stummschalten";

    public override string Glyph => "";

    protected override Task<bool?> ReadAsync() => Task.Run(() =>
    {
        var volume = GetEndpointVolume();
        if (volume is null) return (bool?)null;
        try
        {
            Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
            return muted;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    });

    protected override Task<bool> WriteAsync(bool on) => Task.Run(() =>
    {
        var volume = GetEndpointVolume();
        if (volume is null) return false;
        try
        {
            var context = Guid.Empty;
            return volume.SetMute(on, ref context) == 0;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    });

    /// <summary>Lautstärke-Steuerung des Standard-Aufnahmegeräts (Kommunikation), null wenn keins da ist.</summary>
    private static IAudioEndpointVolume? GetEndpointVolume()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Communications, out var device) != 0 || device is null) return null;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsCtxAll, 0, out var volume));
                return (IAudioEndpointVolume)volume;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private const uint ClsCtxAll = 0x17;

    private enum EDataFlow { Render, Capture, All }

    private enum ERole { Console, Multimedia, Communications }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out nint devices);

        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object anInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);

        [PreserveSig] int UnregisterControlChangeNotify(nint notify);

        [PreserveSig] int GetChannelCount(out uint channelCount);

        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);

        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);

        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);

        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);

        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);

        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);

        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);

        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);

        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);

        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
