namespace SoundBridge.Core.Connection;

/// <summary>One look at the phone's stream on this PC.</summary>
/// <param name="Sending">Whether the phone is sending audio right now, or null when Windows cannot say.</param>
/// <param name="Audible">Whether any sound is arriving in Windows.</param>
public readonly record struct StreamSample(bool? Sending, bool Audible);

/// <summary>
/// Listens for the phone's music on this PC, and restarts its stream.
/// <para>
/// A link can be reported open and still carry nothing, which leaves the phone silent as well as the PC.
/// Windows' Bluetooth audio driver can take the phone's sound and never hand it on; muting and unmuting the
/// stream starts it moving. Windows gives no sign of this, so the only way to tell is to listen. A phone
/// that is simply not playing sounds the same, and gets the same treatment, which it cannot hear.
/// </para>
/// </summary>
public interface IPhoneAudioProbe
{
    /// <summary>
    /// Listens for a few seconds and returns true as soon as sound arrives from the phone, false if none does.
    /// Should honour <paramref name="cancellationToken"/>.
    /// </summary>
    Task<bool> HearsAudioAsync(AudioSource device, CancellationToken cancellationToken);

    /// <summary>
    /// Mutes the phone's stream and unmutes it again. A stream the user muted is left alone.
    /// </summary>
    Task RestartStreamAsync(AudioSource device, CancellationToken cancellationToken);

    /// <summary>A single reading, for watching a link that stays open. Returns at once.</summary>
    Task<StreamSample> SampleAsync(AudioSource device, CancellationToken cancellationToken);
}
