using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SE2ML.Native;

// Owned PCM data only. The Windows default output receives one software-mixed stereo stream.
internal sealed class WaveVoice(WaveOutput output, WaveEffect clip, bool repeat) : ISoundVoice
{
    private double cursor;
    private volatile bool playing;
    private volatile bool paused;
    private float gain;
    private WorldPoint? position;

    public bool Playing => playing;
    public bool? Looping => repeat;
    public void Move(WorldPoint p) { lock (output.Gate) position = p; }
    public void Volume(float value) => Volatile.Write(ref gain, value);
    public void Pause(bool value) => paused = value;
    public void Play() { lock (output.Gate) { output.Start(this); playing = true; } }
    public void Release(bool fadeOut) { lock (output.Gate) { playing = false; output.Remove(this); } }

    internal void Mix(Span<float> stereo, CameraMatrix? listener, float master)
    {
        if (!playing || paused) return;
        playing = Render(clip, ref cursor, repeat, position, listener, master * Volatile.Read(ref gain), stereo);
    }

    internal static bool Render(WaveEffect clip, ref double cursor, bool repeat, WorldPoint? position,
        CameraMatrix? listener, float level, Span<float> stereo)
    {
        float left = level, right = left;
        if (position is { } p && listener is { } m)
        {
            double x = p.X - m.M41, y = p.Y - m.M42, z = p.Z - m.M43;
            double distance = Math.Sqrt(x * x + y * y + z * z);
            double pan = Math.Clamp((x * m.M11 + y * m.M12 + z * m.M13) / Math.Max(1, distance), -1, 1);
            double attenuation = 1 / Math.Max(1, distance / 5);
            left *= (float)(attenuation * Math.Sqrt(1 - Math.Max(0, pan)));
            right *= (float)(attenuation * Math.Sqrt(1 + Math.Min(0, pan)));
        }
        int stride = clip.Channels * 2, frames = clip.Pcm.Length / stride;
        double step = clip.SampleRate / 48000.0;
        for (int i = 0; i < stereo.Length; i += 2)
        {
            int a = (int)cursor, b = a + 1 < frames ? a + 1 : repeat ? 0 : a;
            float fraction = (float)(cursor - a);
            float Sample(int channel)
            {
                int start = channel * 2;
                int v = BinaryPrimitives.ReadInt16LittleEndian(clip.Pcm.AsSpan(a * stride + start));
                int next = BinaryPrimitives.ReadInt16LittleEndian(clip.Pcm.AsSpan(b * stride + start));
                return v + (next - v) * fraction;
            }
            stereo[i] += left * Sample(0);
            stereo[i + 1] += right * Sample(clip.Channels - 1);
            cursor += step;
            if (cursor >= frames)
            {
                if (!repeat) return false;
                cursor %= frames;
            }
        }
        return true;
    }
}

internal sealed class WaveOutput : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Align, Bits, Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")] private static extern uint waveOutOpen(out nint handle, uint device, ref Format format, nint callback, nint instance, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(nint device, nint header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(nint device, nint header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(nint device, nint header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")] private static extern uint waveOutReset(nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")] private static extern uint waveOutClose(nint device);
    private static Format Stereo() => new() { Tag = 1, Channels = 2, Rate = 48000, BytesPerSecond = 192000, Align = 4, Bits = 16 };
    private static readonly uint size = (uint)Marshal.SizeOf<Header>();
    private static readonly int flagsOffset = (int)Marshal.OffsetOf<Header>(nameof(Header.Flags));
    private const int Samples = 960;
    private readonly float[] mixed = new float[Samples];
    private readonly short[] pcm = new short[Samples];
    private readonly List<WaveVoice> voices = [];
    internal readonly object Gate = new();
    private Thread? worker;
    private volatile bool closed;
    private volatile float level = 1;
    private volatile bool hold;
    internal bool Available => !closed;
    private CameraMatrix? camera;
    public static bool Supported()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { var format = Stereo(); return waveOutOpen(out _, uint.MaxValue, ref format, 0, 0, 1) == 0; }
        catch (DllNotFoundException) { return false; }
    }
    internal void Update(float value, bool pause, CameraMatrix? listener)
    {
        lock (Gate) { level = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0; hold = pause; camera = listener; }
    }
    internal void Start(WaveVoice voice)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (worker == null)
        {
            worker = new Thread(Pump) { IsBackground = true, Name = "SE2ML PCM output" };
            worker.Start();
        }
        voices.Add(voice);
    }
    internal void Remove(WaveVoice voice) => voices.Remove(voice);

    private static void Check(uint result)
    {
        if (result != 0) throw new InvalidOperationException($"Windows audio error {result}.");
    }
    private void Pump()
    {
        nint device = 0;
        var buffers = new List<nint>();
        try
        {
            var format = Stereo();
            Check(waveOutOpen(out device, uint.MaxValue, ref format, 0, 0, 0));
            for (int i = 0; i < 4; i++)
            {
                var ptr = Marshal.AllocHGlobal((int)size + 2 * Samples);
                var header = new Header { Data = ptr + (int)size, Length = 2 * Samples };
                Marshal.StructureToPtr(header, ptr, false);
                var result = waveOutPrepareHeader(device, ptr, size);
                if (result != 0) { Marshal.FreeHGlobal(ptr); Check(result); }
                buffers.Add(ptr);
            }
            int index = 0;
            while (!closed)
            {
                var ptr = buffers[index];
                if ((Marshal.ReadInt32(ptr, flagsOffset) & 16) != 0) { Thread.Sleep(3); continue; }
                lock (Gate)
                {
                    if (!hold && voices.Count > 0)
                    {
                        Array.Clear(mixed);
                        foreach (var voice in voices) voice.Mix(mixed, camera, level);
                        for (int i = 0; i < Samples; i++) pcm[i] = (short)Math.Clamp(mixed[i], short.MinValue, short.MaxValue);
                        Marshal.Copy(pcm, 0, ptr + (int)size, Samples);
                        Check(waveOutWrite(device, ptr, size));
                        index = (index + 1) % buffers.Count;
                        continue;
                    }
                }
                Thread.Sleep(10);
            }
        }
        catch (Exception ex)
        {
            LoaderRuntime.Log($"PCM output stopped: {ex.Message}");
            lock (Gate)
            {
                closed = true;
                foreach (var voice in voices.ToArray()) voice.Release(false);
            }
        }
        finally
        {
            if (device != 0)
            {
                waveOutReset(device);
                foreach (var ptr in buffers)
                    if (waveOutUnprepareHeader(device, ptr, size) == 0) Marshal.FreeHGlobal(ptr);
                waveOutClose(device);
            }
        }
    }
    public void Dispose() { closed = true; if (worker?.Join(1000) == false) LoaderRuntime.Log("Windows audio cleanup is still pending."); }
}
