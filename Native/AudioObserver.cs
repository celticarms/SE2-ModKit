using Keen.VRage.Audio;
using Keen.VRage.Core.Game.Components;

namespace SE2ML.Native;

public sealed class AudioObserver : SessionComponent
{
    private readonly EffectMixer mixer = new();
    private volatile bool closed;
    private SoundStage? stage;

    private sealed class Voice(IAudioEventInstance effect,bool looping) : ISoundVoice
    {
        public bool Playing=>!effect.IsInvalid && effect.IsPlaying;
        public bool Looping=>looping;
        public void Move(WorldPoint p)
        {
            if(effect is IAudioEventInstance3D spatial) spatial.UpdatePosition(new(p.X,p.Y,p.Z));
        }
        public void Volume(float gain)=>effect.SetVolume(gain);
        public void Play()=>effect.Play();
        public void Release(bool fadeOut)
        {
            try
            {
                if(effect.IsPlaying)
                {
                    // Automatic disposal is driven by a STOPPED notification. Some pooled
                    // instances do not emit callbacks and must be released synchronously.
                    if(fadeOut && effect.EmitEvents)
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

    private static SoundStage OpenStage(IAudioManager audio)
    {
        var events=audio.AudioEvents.Where(e=>e.IsVanilla && !e.IsMusicTrack && SoundStage.SupportedPath(e.Path))
            .DistinctBy(e=>e.Path).ToDictionary(e=>e.Path);
        ISoundVoice? Create(string path,bool positioned)
        {
            var cue=events[path];
            if(audio.GetEventDescription(cue) is not { } description ||
                description.is3D(out var spatial)!=FMOD.RESULT.OK ||
                description.isOneshot(out var once)!=FMOD.RESULT.OK) return null;
            IAudioEventInstance instance=positioned && spatial ?
                audio.CreateAudioEventInstance3D(cue,emitEvents:true) : audio.CreateAudioEventInstance(cue,emitEvents:true);
            return instance.IsInvalid ? null : new Voice(instance,!once);
        }
        var current=new SoundStage(events.Keys,Create){OpenWave=(clip,loop)=>new WaveVoice(clip,loop)};
        Volatile.Write(ref SoundStage.Current,current);
        return current;
    }

    protected override void OnSessionLoaded() => _ = Run();

    protected override void OnBeforeSessionUnloaded()
    {
        closed = true;
        stage?.Dispose();
        stage=null;
        mixer.Dispose();
    }

    private async Task Run()
    {
        try
        {
            var scene = Session.Scene;
            var audio = Session.ExternalServices.TryGet<IAudioManager>();
            if (audio == null) return;
            IReadOnlyDictionary<string,float>? last = null;
            bool observed = false;
            while (!closed)
            {
                await Task.Delay(20).ConfigureAwait(false);
                if (closed) break;
                var gains = SoundRequests.Current;
                bool mix=gains.Count!=0 || last?.Count>0;
                if (!mix && stage is { Busy:false }) continue;
                await scene.MoveToDCS();
                if (closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading) return;
                if (!audio.IsLoaded)
                {
                    stage?.Dispose();
                    stage=null;
                    mixer.Dispose();
                    last = null;
                    continue;
                }
                stage??=OpenStage(audio);
                stage.Tick();
                if(!mix) continue;
                gains = SoundRequests.Current;
                if (!ReferenceEquals(gains,last))
                {
                    var events = audio.AudioEvents.DistinctBy(e => e.Path).ToDictionary(e => e.Path);
                    mixer.Configure(gains,path => events.TryGetValue(path,out var ev) ? audio.GetEventDescription(ev) : null);
                    last = gains;
                    observed = false;
                    LoaderRuntime.Log($"Audio mapped {mixer.Resolved}/{gains.Count} requested SE2 events");
                }
                mixer.Tick();
                if (!observed && mixer.Active != 0)
                {
                    LoaderRuntime.Log($"Audio applied to {mixer.Active} effect instances");
                    observed = true;
                }
            }
        }
        catch (Exception ex)
        {
            stage?.Dispose();
            stage=null;
            LoaderRuntime.Log($"Audio observer stopped: {ex}");
            mixer.Dispose();
        }
    }
}
