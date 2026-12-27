using System.Runtime.InteropServices;
using SoundBridge.Core.Audio;

namespace SoundBridge.Platform;

/// <summary>
/// The small part of the Windows Core Audio API that SoundBridge uses: finding the audio session Windows
/// plays the phone's music through. The session's volume and its level meter are both reached from there.
/// </summary>
internal static class CoreAudio
{
    private const int Render = 0;
    private const int Capture = 1;
    private const int ActiveDevices = 1;
    private const int AllContexts = 23;
    private const int ExpiredSession = 2;

    /// <summary>
    /// The phone's music sessions on every active output device. Usually one; for a moment after a reconnect
    /// the previous link's session can still be listed beside the new one. Throws on COM failure.
    /// </summary>
    public static List<object> FindPhoneMusicSessions(string phoneName) =>
        [.. FindPhoneMusicSessionsByDevice(phoneName).Select(found => found.Session)];

    /// <summary>
    /// For the log: every music stream Windows lists for the phone with its state, volume and output device,
    /// and the default output. Never throws.
    /// </summary>
    public static string Describe(string phoneName)
    {
        try
        {
            var streams = FindPhoneMusicSessionsByDevice(phoneName).Select(found =>
            {
                var stateKnown = ((IAudioSessionControl2)found.Session).GetState(out var state) == 0;
                var volume = (ISimpleAudioVolume)found.Session;
                var levelKnown = volume.GetMasterVolume(out var level) == 0;
                var muteKnown = volume.GetMute(out var muted) == 0;
                return $"[{(!stateKnown ? "state unknown" : state == 1 ? "active" : "inactive")}, " +
                    $"{(levelKnown ? level.ToString("P0") : "volume unknown")}, " +
                    $"{(!muteKnown ? "mute unknown" : muted ? "muted" : "not muted")}, on '{NameOf(found.Device)}']";
            }).ToList();

            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            var output = enumerator.GetDefaultAudioEndpoint(Render, 0, out var device) == 0 ? NameOf(device) : "none";
            var sending = IsSending(phoneName) switch { true => "yes", false => "no", null => "unknown" };
            return $"Phone sending: {sending}. Streams: {(streams.Count == 0 ? "none" : string.Join(' ', streams))}. Default output: '{output}'.";
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return $"Audio state unreadable: {ex.Message} (0x{ex.HResult:X8}).";
        }
    }

    /// <summary>
    /// Whether the phone is sending audio right now, as the driver reports it on the jack of the phone's
    /// "A2DP SNK" input. Null when Windows lists no such input or does not say. Throws on COM failure.
    /// After AudioPlaybackConnector2 by N0ahTM (MIT).
    /// </summary>
    public static bool? IsSending(string phoneName)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        Check(enumerator.EnumAudioEndpoints(Capture, ActiveDevices, out var devices));
        Check(devices.GetCount(out var count));
        bool? sending = null;
        for (var d = 0; d < count; d++)
        {
            Check(devices.Item(d, out var device));
            if (PhoneAudioSessions.IsMusicSessionOf(NameOf(device), phoneName) && JackConnected(device) is { } connected)
            {
                sending = sending == true || connected;
            }
        }

        return sending;
    }

    private static bool? JackConnected(IMMDevice device)
    {
        var topologyId = typeof(IDeviceTopology).GUID;
        if (device.Activate(ref topologyId, AllContexts, 0, out var topology) != 0 ||
            ((IDeviceTopology)topology).GetConnector(0, out var connector) != 0 ||
            connector.GetConnectedTo(out var adapter) != 0)
        {
            return null;
        }

        var jackId = typeof(IKsJackDescription).GUID;
        if (((IPart)adapter).Activate(AllContexts, ref jackId, out var jack) != 0 ||
            ((IKsJackDescription)jack).GetJackCount(out var jacks) != 0 || jacks == 0 ||
            ((IKsJackDescription)jack).GetJackDescription(0, out var description) != 0)
        {
            return null;
        }

        return description.IsConnected != 0;
    }

    private static string NameOf(IMMDevice device)
    {
        // PKEY_Device_FriendlyName
        var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        if (device.OpenPropertyStore(0, out var store) != 0 || store.GetValue(ref key, out var value) != 0)
        {
            return "unnamed";
        }

        try
        {
            const ushort lpwstr = 31;
            return value.Type == lpwstr ? Marshal.PtrToStringUni(value.Pointer) ?? "unnamed" : "unnamed";
        }
        finally
        {
            _ = PropVariantClear(ref value);
        }
    }

    private static List<(object Session, IMMDevice Device)> FindPhoneMusicSessionsByDevice(string phoneName)
    {
        var found = new List<(object, IMMDevice)>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        Check(enumerator.EnumAudioEndpoints(Render, ActiveDevices, out var devices));
        Check(devices.GetCount(out var deviceCount));

        for (var d = 0; d < deviceCount; d++)
        {
            Check(devices.Item(d, out var device));
            var iid = typeof(IAudioSessionManager2).GUID;
            Check(device.Activate(ref iid, AllContexts, 0, out var activated));
            Check(((IAudioSessionManager2)activated).GetSessionEnumerator(out var sessions));
            Check(sessions.GetCount(out var sessionCount));

            for (var s = 0; s < sessionCount; s++)
            {
                Check(sessions.GetSession(s, out var session));
                var control = (IAudioSessionControl2)session;
                if (control.GetState(out var state) == 0 && state != ExpiredSession &&
                    control.GetDisplayName(out var displayName) == 0 &&
                    PhoneAudioSessions.IsMusicSessionOf(displayName, phoneName))
                {
                    found.Add((session, device));
                }
            }
        }

        return found;
    }

    public static bool IsExpected(Exception exception) =>
        exception is COMException or InvalidCastException or UnauthorizedAccessException;

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey(Guid format, int id)
{
    public Guid Format = format;
    public int Id = id;
}

// Only the string case is read; the second pointer is there so the size matches PROPVARIANT.
[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort Type;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public nint Pointer;
    public nint Second;
}

[Guid("2A07407E-6497-4A18-9787-32F79BD0D98F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDeviceTopology
{
    [PreserveSig]
    int GetConnectorCount(out int count);

    [PreserveSig]
    int GetConnector(int index, out IConnector connector);
}

[Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IConnector
{
    [PreserveSig]
    int GetConnectorType(out int type);

    [PreserveSig]
    int GetDataFlow(out int flow);

    [PreserveSig]
    int ConnectTo(IConnector other);

    [PreserveSig]
    int Disconnect();

    [PreserveSig]
    int IsConnected(out int connected);

    [PreserveSig]
    int GetConnectedTo(out IConnector other);
}

// The methods before Activate are never called; only their places matter.
[Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPart
{
    [PreserveSig]
    int GetName(out nint name);

    [PreserveSig]
    int GetLocalId(out int id);

    [PreserveSig]
    int GetGlobalId(out nint id);

    [PreserveSig]
    int GetPartType(out int type);

    [PreserveSig]
    int GetSubType(out Guid type);

    [PreserveSig]
    int GetControlInterfaceCount(out int count);

    [PreserveSig]
    int GetControlInterface(int index, out nint control);

    [PreserveSig]
    int EnumPartsIncoming(out nint parts);

    [PreserveSig]
    int EnumPartsOutgoing(out nint parts);

    [PreserveSig]
    int GetTopologyObject(out nint topology);

    [PreserveSig]
    int Activate(int context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
}

[StructLayout(LayoutKind.Sequential)]
internal struct JackDescription
{
    public int ChannelMapping;
    public int Color;
    public int ConnectionType;
    public int GeoLocation;
    public int GenLocation;
    public int PortConnection;
    public int IsConnected;
}

[Guid("4509F757-2D46-4637-8E62-CE7DB944F57B")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsJackDescription
{
    [PreserveSig]
    int GetJackCount(out int count);

    [PreserveSig]
    int GetJackDescription(int jack, out JackDescription description);
}

[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig]
    int GetCount(out int count);

    [PreserveSig]
    int GetAt(int index, out PropertyKey key);

    [PreserveSig]
    int GetValue(ref PropertyKey key, out PropVariant value);
}

// Each interface lists only the methods that are called, plus any that come before them: the order must
// match the COM interface exactly, and nothing after the last one used is needed.

[ComImport]
[Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorCom;

[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig]
    int GetCount(out int count);

    [PreserveSig]
    int Item(int index, out IMMDevice device);
}

[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(ref Guid iid, int context, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    [PreserveSig]
    int OpenPropertyStore(int access, out IPropertyStore properties);
}

[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig]
    int GetAudioSessionControl(nint sessionId, int flags, out nint control);

    [PreserveSig]
    int GetSimpleAudioVolume(nint sessionId, int flags, out nint volume);

    [PreserveSig]
    int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
}

[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig]
    int GetCount(out int count);

    [PreserveSig]
    int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig]
    int GetState(out int state);

    [PreserveSig]
    int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
}

[Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig]
    int SetMasterVolume(float level, ref Guid context);

    [PreserveSig]
    int GetMasterVolume(out float level);

    [PreserveSig]
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);

    [PreserveSig]
    int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    /// <summary>Peak sample value over the last device period, 0 to 1, taken before the session's volume is applied.</summary>
    [PreserveSig]
    int GetPeakValue(out float peak);
}
