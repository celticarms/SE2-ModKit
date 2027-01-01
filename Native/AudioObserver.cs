using Keen.VRage.Audio.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.InProcess;
using Keen.VRage.Audio;
using Keen.VRage.Core.Game.Components;

namespace SE2ML.Native;

public sealed class AudioObserver : SessionComponent
{
    private readonly EffectMixer mixer = new();
    private volatile bool closed;
    private SoundStage? stage;

    private sealed class Voice(IAudioEventInstance effect) : ISoundVoice
    {
        public bool Playing => !effect.IsInvalid && effect.IsPlaying;
        public bool? Looping => null;
        public void Pause(bool paused) { if (paused) effect.Pause(); else effect.Resume(); }
        public void Move(WorldPoint p)
        {
            if (effect is IAudioEventInstance3D spatial) spatial.UpdatePosition(new(p.X, p.Y, p.Z));
        }
        public void Volume(float gain) => effect.SetVolume(gain);
        public void Play() => effect.Play();
        public void Release(bool fadeOut)
        {
            try
            {
                if (effect.IsPlaying)
                {
                    // Automatic disposal is driven by a STOPPED notification. Some pooled
                    // instances do not emit callbacks and must be released synchronously.
                    if (fadeOut && effect.EmitEvents)
                    {
                        effect.MarkDisposeOnStop();
                        effect.Stop(true);
                        return;
                    }
                    effect.Stop(false);
                }
            }
            catch { effect.Dispose(); throw; }
            effect.Dispose();
        }
    }

    private readonly Dictionary<SpatialAudioComponent, Entity> components = new();
    private readonly WaveOutput waves = new();
    private bool ready;

    private void OpenStage(IAudioManager? audio)
    {
        var events = audio?.AudioEvents.Where(e => e.IsVanilla && !e.IsMusicTrack && SoundStage.SupportedPath(e.Path))
            .DistinctBy(e => e.Path).ToDictionary(e => e.Path) ?? [];
        ISoundVoice? Create(string path, bool positioned)
        {
            var cue = events[path];
            IAudioEventInstance instance = positioned ?
                audio!.CreateAudioEventInstance3D(cue, emitEvents: true) : audio!.CreateAudioEventInstance(cue, emitEvents: true);
            if (instance.IsInvalid) { instance.Dispose(); return null; }
            return new Voice(instance);
        }
        bool output = waves.Available && WaveOutput.Supported();
        stage = new SoundStage(events.Keys, Create) { OpenWave = output ? (clip, loop) => new WaveVoice(waves, clip, loop) : null };
        SoundRequests.Snapshot = new([.. events.Keys.Order()], []);
        ready = audio != null;
        SoundRequests.Capabilities = new(events.Count > 0, ready, ready && Session.SessionComponents.FirstOrDefault<IInProcessReplicationPairingProvider>() != null, output);
        Volatile.Write(ref SoundStage.Current, stage);
        LoaderRuntime.Log($"Audio: {events.Count} events, Windows output={output}");
    }

    private void Track(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is SpatialAudioComponent spatial) components[spatial] = entity;
    }
    private void Forget(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is SpatialAudioComponent spatial) components.Remove(spatial);
    }
    protected override void OnSessionLoaded()
    {
        foreach (var entity in Session.Entities) Track(entity);
        Session.OnEntityAddedToScene.Add(Track);
        Session.OnEntityRemovedFromScene.Add(Forget);
        _ = Run();
    }
    protected override void OnBeforeSessionUnloaded()
    {
        closed = true;
        Session.OnEntityAddedToScene.Remove(Track);
        Session.OnEntityRemovedFromScene.Remove(Forget);
        components.Clear();
        Reset();
        waves.Dispose();
    }
    private void Reset()
    {
        stage?.Dispose();
        stage = null;
        mixer.Dispose();
        SoundRequests.Snapshot = new([], []);
        SoundRequests.Capabilities = new(false, false, false, false);
    }

    private static BlockInfo? PairedBlock(IInProcessReplicationPairingProvider? provider, Entity entity)
    {
        if (provider == null || entity.TryGet<Keen.Game2.Simulation.WorldObjects.Tools.ToolComponent>() != null)
            return null;

        // Replication can retire the server object before the client stops its sound.
        // Keen throws both a typed missing-pair error and a plain Exception for a dead pair.
        Entity? paired;
        try { paired = provider.GetPairedObject(entity); }
        catch (Exception ex) when (ex is NoMatchingLocalPairingException || ex.GetType() == typeof(Exception))
        {
            return null;
        }
        return paired != null && InteractionPairs.Server.TryGetValue(paired, out var key)
            ? Bridge.Find(key.Id) : null;
    }

    private void Sample()
    {
        var provider = Session.SessionComponents.FirstOrDefault<IInProcessReplicationPairingProvider>();
        try
        {
            foreach (var (spatial, entity) in components)
            {
                if (spatial.AudioEventInstances is not { Count: > 0 } instances) continue;
                var block = PairedBlock(provider, entity);
                foreach (var voice in instances.Values) if (voice != null) mixer.Observe(voice, block);
            }
        }
        finally { mixer.Finish(); }
    }

    private async Task Run()
    {
        var scene = Session.Scene;
        long next = 0;
        bool mixing = false, warned = false;
        while (!closed)
        {
            await Task.Delay(20).ConfigureAwait(false);
            if (closed) return;
            bool requested = SoundRequests.Current.Count != 0;
            if (!requested && !mixing && stage is { Busy: false } && Environment.TickCount64 < next) continue;
            await scene.MoveToDCS();
            if (closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading) return;
            try
            {
                var audio = Session.ExternalServices.TryGet<IAudioManager>();
                if (audio?.IsLoaded != true) audio = null;
                if (stage == null || ready != (audio != null)) { Reset(); OpenStage(audio); }
                if (!waves.Available && SoundRequests.Capabilities.WaveOutput)
                {
                    SoundRequests.Capabilities = SoundRequests.Capabilities with { WaveOutput = false };
                    stage!.OpenWave = null;
                }
                if (stage!.Busy)
                {
                    float gain = audio?.GetMasterVolume() ?? 1;
                    if (audio != null)
                        foreach (var bus in audio.AudioBuses)
                            if (bus.Path == "bus:/SFX") { gain *= audio.GetVolume(bus); break; }
                    waves.Update(gain, ClientAccess.ReadPause?.Invoke() == true, ClientAccess.Current?.Session.Camera?.World);
                    stage.Tick();
                }
                if (requested || mixing || Environment.TickCount64 >= next)
                {
                    next = Environment.TickCount64 + 250;
                    if (audio != null) Sample();
                    mixing = requested;
                }
            }
            catch (Exception ex)
            {
                if (!warned) LoaderRuntime.Log($"Audio client update: {ex}");
                warned = true;
            }
        }
    }
}
