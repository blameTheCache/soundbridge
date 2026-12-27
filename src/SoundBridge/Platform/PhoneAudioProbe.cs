using System.Diagnostics;
using System.Runtime.InteropServices;
using SoundBridge.Core.Audio;
using SoundBridge.Core.Connection;
using SoundBridge.Core.Diagnostics;

namespace SoundBridge.Platform;

/// <summary>
/// Reads the level meter of the phone's audio session, and whether the phone is sending, and restarts that
/// session's stream.
/// Separate from <see cref="PhoneLevelMeter"/>, which only runs while the window is on screen: the automatic
/// connect this serves usually happens with the app hidden in the tray.
/// </summary>
internal sealed class PhoneAudioProbe(ILog log) : IPhoneAudioProbe
{
    private const string Category = "Audio";
    private int _samples;

    private static readonly TimeSpan ListenFor = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(50);

    public Task<bool> HearsAudioAsync(AudioSource device, CancellationToken cancellationToken) => Task.Run(
        async () =>
        {
            var clock = Stopwatch.StartNew();
            var read = false;
            var failure = 0;
            var loudest = 0f;
            TimeSpan? streamSeen = null;
            while (clock.Elapsed < ListenFor)
            {
                // Looked up every time: the session appears only some time after the link opens. Right after
                // sign-in the look-up itself can fail for a moment, so a failure is not the end of listening.
                List<object> sessions;
                try
                {
                    sessions = CoreAudio.FindPhoneMusicSessions(device.Name);
                }
                catch (Exception ex) when (CoreAudio.IsExpected(ex))
                {
                    failure = ex.HResult;
                    sessions = [];
                }

                foreach (var session in sessions)
                {
                    streamSeen ??= clock.Elapsed;
                    var result = ((IAudioMeterInformation)session).GetPeakValue(out var peak);
                    if (result != 0)
                    {
                        failure = result;
                        continue;
                    }

                    read = true;
                    loudest = Math.Max(loudest, peak);
                    if (peak > LevelTracker.SilenceThreshold)
                    {
                        log.Info(Category, $"Heard '{device.Name}' after {clock.ElapsedMilliseconds} ms (peak {peak:0.0000}). {CoreAudio.Describe(device.Name)}");
                        return true;
                    }
                }

                await Task.Delay(SampleEvery, cancellationToken).ConfigureAwait(false);
            }

            var stream = streamSeen is { } seen ? $"stream listed after {seen.TotalMilliseconds:0} ms" : "Windows listed no stream";
            log.Info(Category, $"Heard nothing from '{device.Name}' in {ListenFor.TotalSeconds:0} s: {stream}, loudest peak {loudest:0.000000}, last meter error 0x{failure:X8}. {CoreAudio.Describe(device.Name)}");

            // A meter that never answered says nothing; only a reading of nothing counts as silence.
            if (!read && failure != 0)
            {
                throw new COMException("The phone's level meter could not be read.", failure);
            }

            return false;
        },
        cancellationToken);

    public Task<StreamSample> SampleAsync(AudioSource device, CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            var sending = CoreAudio.IsSending(device.Name);

            // The meter only matters while the phone is sending.
            var audible = sending == true && CoreAudio.FindPhoneMusicSessions(device.Name).Exists(session =>
                ((IAudioMeterInformation)session).GetPeakValue(out var peak) != 0 || peak > LevelTracker.SilenceThreshold);

            // Each reading leaves COM wrappers behind, and an app idle in the tray allocates too little to have
            // them collected: handles and memory would grow for as long as the link stays open.
            if (++_samples % 30 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return new StreamSample(sending, audible);
        },
        cancellationToken);

    public Task RestartStreamAsync(AudioSource device, CancellationToken cancellationToken) =>
        Task.Run(() => PhoneVolumeControl.RestartStreamAsync(device.Name, log, cancellationToken), cancellationToken);
}
