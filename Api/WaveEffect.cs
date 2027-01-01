namespace SE2ML;

/// <summary>Short, uncompressed 16-bit little-endian PCM effect. Reuse across plays.</summary>
public sealed class WaveEffect
{
    public int Channels { get; }
    public int SampleRate { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds(Pcm.Length / (2.0 * Channels * SampleRate));
    internal byte[] Pcm { get; }
    public static WaveEffect Load(string path)
    {
        using var stream = File.OpenRead(path);
        return new(stream);
    }
    public WaveEffect(Stream stream)
    {
        using var r = new BinaryReader(stream, System.Text.Encoding.ASCII, true);
        if (!stream.CanSeek || stream.Length - stream.Position is < 44 or > 8388608 ||
            r.ReadUInt32() != 0x46464952 || r.ReadUInt32() != stream.Length - stream.Position ||
            r.ReadUInt32() != 0x45564157) throw new InvalidDataException("Expected RIFF WAVE up to 8 MiB.");
        byte[]? samples = null;
        while (stream.Position < stream.Length)
        {
            var kind = r.ReadUInt32();
            var size = r.ReadUInt32();
            var next = stream.Position + size + (size & 1);
            if (next > stream.Length) throw new InvalidDataException("Truncated WAV chunk.");
            if (kind == 0x20746d66)
            {
                if (Channels != 0 || size < 16 || r.ReadUInt16() != 1) throw new InvalidDataException("Expected PCM.");
                Channels = r.ReadUInt16();
                SampleRate = r.ReadInt32();
                if (Channels is not (1 or 2) || SampleRate is < 8000 or > 96000 ||
                    r.ReadInt32() != SampleRate * Channels * 2 || r.ReadUInt16() != Channels * 2 || r.ReadUInt16() != 16)
                    throw new InvalidDataException("Use mono or stereo 16-bit PCM at 8–96 kHz.");
            }
            if (kind == 0x61746164)
            {
                if (samples != null) throw new InvalidDataException("Duplicate WAV data.");
                samples = r.ReadBytes((int)size);
                if (samples.Length != size) throw new EndOfStreamException();
            }
            stream.Position = next;
        }
        if (Channels == 0 || samples is not { Length: > 0 } || samples.Length % (Channels * 2) != 0 ||
            samples.Length > SampleRate * Channels * 2 * 15) throw new InvalidDataException("Use a complete effect up to 15 seconds.");
        Pcm = samples;
    }
}

public sealed partial class ModContext
{
    public SoundPlayback? PlayVoice(WaveEffect clip, float volume = 1, WorldPoint? position = null)
        => PlayClip(clip, volume, false, position, SoundGroup.Voice);
    public SoundPlayback? PlayEffect(WaveEffect clip, WorldPoint position, float volume = 1, bool loop = false)
        => PlayClip(clip, volume, loop, position, SoundGroup.CustomEffects);
    /// <summary>Play a listener-relative PCM effect on the Windows output device.</summary>
    public SoundPlayback? PlayEffect(WaveEffect clip, float volume = 1, bool loop = false)
    {
        return PlayClip(clip, volume, loop, null, SoundGroup.CustomEffects);
    }
    private SoundPlayback? PlayClip(WaveEffect clip, float volume, bool loop, WorldPoint? position, SoundGroup group)
    {
        if (position.HasValue) SoundPlayback.Validate(position.Value);
        ArgumentNullException.ThrowIfNull(clip);
        if (volume is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(volume));
        return Volatile.Read(ref SoundStage.Current)?.Add("PCM", position, volume, this, clip, loop, group);
    }
}
