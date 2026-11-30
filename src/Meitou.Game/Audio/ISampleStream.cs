namespace Meitou.Game.Audio;

/// <summary>
/// Samples made as they are played (Meitou's; an engine's synthesizer, docs/audio.md "Generated sounds"): the voice that plays a clip with a stream
/// asks it for each block's frames, interleaved at the clip's rate and channels, instead of reading recorded samples. Read on the audio thread
/// only; what the host changes (an engine's speed) it publishes to the stream's own fields.
/// </summary>
public interface ISampleStream
{
    /// <summary>
    /// Fills <paramref name="buffer"/> with the next samples.
    /// </summary>
    void Read(Span<float> buffer);
}
