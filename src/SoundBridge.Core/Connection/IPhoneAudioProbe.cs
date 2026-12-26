namespace SoundBridge.Core.Connection;

/// <summary>
/// Listens for the phone's music on this PC.
/// <para>
/// The first link of a session can be reported open and still carry nothing, which leaves the phone silent
/// as well as the PC. Opening it again brings the sound. Windows gives no sign of this, so the only way to
/// tell is to listen. A phone that is simply not playing sounds the same, and gets the same fresh link.
/// </para>
/// </summary>
public interface IPhoneAudioProbe
{
    /// <summary>
    /// Listens for a few seconds and returns true as soon as sound arrives from the phone, false if none does.
    /// Should honour <paramref name="cancellationToken"/>.
    /// </summary>
    Task<bool> HearsAudioAsync(AudioSource device, CancellationToken cancellationToken);
}
