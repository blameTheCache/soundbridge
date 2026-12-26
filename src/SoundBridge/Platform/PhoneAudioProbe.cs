using System.Diagnostics;
using System.Runtime.InteropServices;
using SoundBridge.Core.Audio;
using SoundBridge.Core.Connection;

namespace SoundBridge.Platform;

/// <summary>
/// Reads the level meter of the phone's audio session for a few seconds. Separate from
/// <see cref="PhoneLevelMeter"/>, which only runs while the window is on screen: the automatic connect this
/// serves usually happens with the app hidden in the tray.
/// </summary>
internal sealed class PhoneAudioProbe : IPhoneAudioProbe
{
    private static readonly TimeSpan ListenFor = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(50);

    public Task<bool> HearsAudioAsync(AudioSource device, CancellationToken cancellationToken) => Task.Run(
        async () =>
        {
            var clock = Stopwatch.StartNew();
            var read = false;
            var failure = 0;
            while (clock.Elapsed < ListenFor)
            {
                // Looked up every time: the session appears only some time after the link opens.
                foreach (var session in CoreAudio.FindPhoneMusicSessions(device.Name))
                {
                    var result = ((IAudioMeterInformation)session).GetPeakValue(out var peak);
                    if (result != 0)
                    {
                        failure = result;
                        continue;
                    }

                    read = true;
                    if (peak > LevelTracker.SilenceThreshold)
                    {
                        return true;
                    }
                }

                await Task.Delay(SampleEvery, cancellationToken).ConfigureAwait(false);
            }

            // A meter that never answered says nothing; only a reading of nothing counts as silence.
            if (!read && failure != 0)
            {
                throw new COMException("The phone's level meter could not be read.", failure);
            }

            return false;
        },
        cancellationToken);
}
