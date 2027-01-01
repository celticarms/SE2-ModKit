using SE2ML;
using SE2ML.Native;

internal static class AudioChecks
{
    internal static void Run()
    {
        static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            if (!ok) throw new Exception($"Audio check failed at {line}");
        }
        const string path = "event:/SFX/Block/ThrusterAtm_1m";
        var volume = new RelativeVolume(path);
        float level = .8f;
        for (int i = 0; i < 100; i++) level = volume.Apply(level, .5f);
        Check(level == .4f && volume.Apply(level, 1) == .8f);
        Check(volume.Apply(.6f, 0) == 0 && volume.Apply(0, 1) == .6f);
        Check(!volume.Owns(.75f));
        volume.Apply(.8f, .5f);
        volume.Confirm(.39999f);
        Check(volume.Apply(.39999f, .5f) == .4f);
        Check(SoundRequests.Classify(path) == SoundGroup.Atmospheric);
        Check(SoundRequests.Classify("event:/SFX/Particle/ParticleElectricity", "Drill500") == SoundGroup.Other);
        Check(SoundRequests.Classify("event:/SFX/Tool/WelderTool") == SoundGroup.HandWelder);
        Check(SoundRequests.Classify("event:/SFX/Block/WelderBlockBig") == SoundGroup.ShipWelder);
        Check(SoundRequests.Classify("event:/SFX/Block/ThrusterIonLRG") == SoundGroup.Ion);
        Check(SoundRequests.Classify("event:/SFX/Block/HydrogenEngine") != SoundGroup.Hydrogen);
        var a = new ModContext("AudioTestA", _ => { });
        var b = new ModContext("AudioTestB", _ => { });
        var world = new WorldInfo(110);
        a.Transition(world, true);
        b.Transition(world, true);
        const string weld = "event:/SFX/Block/Welder/Welder400Contact";
        const string grind = "event:/SFX/Block/Grinder/Grinder400Contact";
        float Read(string cue) => SoundRequests.Gain(cue, SoundRequests.Classify(cue));
        Check(Read(weld) == 1 && Read(grind) == 1);
        using var welder = a.ScaleSoundGroup(SoundGroup.ShipWelder, .32f);
        Check(Read(weld) == .32f && Read(grind) == 1);
        using var grinder = b.ScaleSoundGroup(SoundGroup.ShipGrinder, .65f);
        Check(Read(weld) == .32f && Read(grind) == .65f);
        welder.Dispose();
        Check(Read(weld) == 1 && Read(grind) == .65f);
        grinder.Dispose();
        Check(Read(weld) == 1 && Read(grind) == 1);
        using var scale = a.ScaleSoundGroup(SoundGroup.Engines, .6f);
        using var other = b.ScaleSound(path, .25f);
        using var voice = a.ScaleSoundGroup(SoundGroup.Voice, .1f);
        Check(SoundRequests.Gain("PCM", SoundGroup.CustomEffects) == 1);
        Check(SoundRequests.Gain(path, SoundGroup.Atmospheric) == .25f);
        Check(SoundRequests.Gain("different", SoundGroup.Ion) == .6f);
        b.Transition(world, false);
        Check(SoundRequests.Gain(path, SoundGroup.Atmospheric) == .6f);
        try { a.ScaleSound("event:/Music/Track", .5f); Check(false); } catch (ArgumentException) { }
        using var stage = new SoundStage([path], (_, _) => new Fake());
        SoundStage.Current = stage;
        Check(a.PlaySound("event:/SFX/unknown") == null);
        var sound = a.PlaySound(path)!;
        stage.Tick();
        sound.Pause();
        stage.Tick();
        Check(sound.IsPaused && sound.Looping == null);
        sound.Resume();
        stage.Tick();
        Check(sound.IsPlaying && !sound.IsPaused);
        a.Transition(world, false);
        stage.Tick();
        Check(!stage.Busy && !sound.IsPlaying && SoundRequests.Current.Count == 0);
        a.Transition(new(111), true);
        Check(SoundRequests.Gain(path, SoundGroup.Atmospheric) == 1);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(40); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(24000); w.Write(48000);
        w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(4);
        w.Write((short)1000); w.Write((short)3000);
        stream.Position = 0;
        var clip = new WaveEffect(stream);
        Check(a.PlayEffect(clip) == null);
        a.Transition(new(111), false);
        float[] samples = new float[8];
        // Muting one source must advance its cursor and leave other voices intact.
        float[] mix = [17, -19];
        double muted = 0;
        Check(WaveVoice.Render(clip, ref muted, true, null, null, 0, mix));
        Check(muted == .5 && mix[0] == 17 && mix[1] == -19);
        Array.Clear(mix);
        Check(WaveVoice.Render(clip, ref muted, true, null, null, 1, mix));
        Check(mix[0] == 2000 && mix[1] == 2000);
        double offset = 0;
        Check(WaveVoice.Render(clip, ref offset, true, null, null, .5f, samples));
        Check(offset == 0 && samples.SequenceEqual(new float[] { 500, 500, 1000, 1000, 1500, 1500, 1000, 1000 }));
        CameraMatrix listener = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
        Check(!WaveVoice.Render(clip, ref offset, false, new(10, 0, 0), listener, 1, samples));
        Check(samples[0] == 500 && samples[1] == 1000);
        Console.WriteLine("Audio gain, transitions, unavailable features, voice lifetime and PCM mixing passed.");
    }

    private sealed class Fake : ISoundVoice
    {
        public bool Playing { get; private set; }
        public bool? Looping => null;
        public void Pause(bool pause) => Playing = !pause;
        public void Move(WorldPoint point) { }
        public void Volume(float value) { }
        public void Play() => Playing = true;
        public void Release(bool fadeOut) => Playing = false;
    }
}
