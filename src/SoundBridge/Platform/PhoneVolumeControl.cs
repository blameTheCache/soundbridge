using System.Diagnostics;
using System.Runtime.InteropServices;
using SoundBridge.Core.Audio;
using SoundBridge.Core.Diagnostics;

namespace SoundBridge.Platform;

/// <summary>
/// Reads and sets the volume of the phone's music on this PC through its Windows audio session, the same
/// control the Volume mixer offers. It changes neither the phone's own volume nor any other sound on the PC,
/// and SoundBridge still never touches the audio itself.
/// <para>
/// Nothing is cached: every call looks the session up afresh, because Windows may create a new one when
/// the link is opened. Call from a background thread.
/// </para>
/// </summary>
internal sealed class PhoneVolumeControl(ILog log)
{
    private const string Category = "Volume";
    private const int ActiveSession = 1;

    // Shared by every instance. A restart mutes the stream for a moment; that mute is not the user's, so Read
    // does not report it. It is undone afterwards unless the user chose "muted" in that moment.
    private static int _restarting;
    private static int _muteChoices;
    private static volatile bool _lastMuteChoice;

    /// <summary>
    /// The current volume, or null when Windows has no music stream for this phone right now. If Windows
    /// lists more than one (the previous link's stream can linger briefly), the loudest is reported: that is
    /// the one that matters to the listener, and the one a remembered lower level has not reached yet.
    /// </summary>
    public PhoneVolume? Read(string phoneName)
    {
        PhoneVolume? found = null;
        Visit(phoneName, volume =>
        {
            Marshal.ThrowExceptionForHR(volume.GetMasterVolume(out var level));
            Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
            var candidate = new PhoneVolume(level, muted && Volatile.Read(ref _restarting) == 0);
            if (found is null || Loudness(candidate) > Loudness(found))
            {
                found = candidate;
            }
        });
        return found;

        static float Loudness(PhoneVolume volume) => volume.Muted ? 0f : volume.Level;
    }

    public bool SetLevel(string phoneName, float level)
    {
        var context = Guid.Empty;
        return Visit(phoneName, volume => Marshal.ThrowExceptionForHR(volume.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref context))) > 0;
    }

    public bool SetMuted(string phoneName, bool muted)
    {
        var context = Guid.Empty;
        _lastMuteChoice = muted;
        Interlocked.Increment(ref _muteChoices);
        return Visit(phoneName, volume => Marshal.ThrowExceptionForHR(volume.SetMute(muted, ref context))) > 0;
    }

    /// <summary>
    /// Mutes the phone's stream and unmutes it again, which makes Windows stop and start it. Windows'
    /// Bluetooth driver can leave a new stream running but handing nothing on, and this gets the sound through.
    /// A stream the user muted is left alone. Throws on COM failure.
    /// </summary>
    public static async Task RestartStreamAsync(string phoneName, ILog log, CancellationToken cancellationToken)
    {
        var context = Guid.Empty;
        var choices = Volatile.Read(ref _muteChoices);
        var muted = new List<object>();
        var streams = 0;
        Interlocked.Increment(ref _restarting);
        try
        {
            foreach (var session in CoreAudio.FindPhoneMusicSessions(phoneName))
            {
                streams++;
                var volume = (ISimpleAudioVolume)session;
                if (volume.GetMute(out var already) == 0 && !already)
                {
                    Marshal.ThrowExceptionForHR(volume.SetMute(true, ref context));
                    muted.Add(session);
                }
            }

            // Unmute as soon as the stream has stopped, or after a second if Windows never says it did.
            var clock = Stopwatch.StartNew();
            while (muted.Exists(IsActive) && clock.Elapsed < TimeSpan.FromSeconds(1))
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }

            log.Info(Category, $"Stream restart: {streams} stream(s), muted {muted.Count} (one the user muted is left alone), " +
                (muted.Count == 0 ? "nothing to wait for." : muted.Exists(IsActive) ? "still active after 1 s." : $"stopped after {clock.ElapsedMilliseconds} ms."));
        }
        finally
        {
            // Also when cancelled: Windows remembers a session's mute, and this one must not outlive the call.
            if (Volatile.Read(ref _muteChoices) == choices || !_lastMuteChoice)
            {
                foreach (var session in muted)
                {
                    var result = ((ISimpleAudioVolume)session).SetMute(false, ref context);
                    log.Info(Category, $"Stream restart: unmute returned 0x{result:X8}.");
                }
            }

            Interlocked.Decrement(ref _restarting);
        }

        static bool IsActive(object session) =>
            ((IAudioSessionControl2)session).GetState(out var state) == 0 && state == ActiveSession;
    }

    /// <summary>Applies <paramref name="action"/> to each of the phone's music sessions. Returns how many there were.</summary>
    private int Visit(string phoneName, Action<ISimpleAudioVolume> action)
    {
        var visited = 0;
        try
        {
            foreach (var session in CoreAudio.FindPhoneMusicSessions(phoneName))
            {
                action((ISimpleAudioVolume)session);
                visited++;
            }
        }
        catch (Exception ex) when (CoreAudio.IsExpected(ex))
        {
            log.Warn(Category, $"Could not reach the phone's audio session: {ex.Message} (0x{ex.HResult:X8})");
        }

        return visited;
    }
}
