using System.Reflection;
using System.Runtime.InteropServices;
using Keen.VRage.Library.Utils;
using Keen.VRage.Core;
using FMOD;

namespace SE2ML.Native;

// Keep the game's Studio mixer and device. Resolve the version-sensitive field only on the audio scene.
internal sealed class WaveVoice : ISoundVoice
{
    private Sound sound;
    private Channel channel;
    private bool released;
    public bool Looping { get; }
    public bool Playing => !released && channel.isPlaying(out var active)==RESULT.OK && active;

    private static void Check(RESULT result)
    {
        if(result!=RESULT.OK) throw new InvalidOperationException($"FMOD {result}");
    }

    public WaveVoice(WaveEffect clip,bool loop)
    {
        var type=typeof(Keen.VRage.Audio.IAudioManager).Assembly.GetType("Keen.VRage.Audio.AudioManager",true)!;
        var singleton=typeof(DisposableSingleton<>).MakeGenericType(type);
        var manager=singleton.GetProperty("Instance",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(null);
        if(manager==null || type.GetField("_system",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(manager)
            is not FMOD.Studio.System studio || !studio.isValid()) throw new InvalidOperationException("Game mixer unavailable.");
        Check(studio.getCoreSystem(out var core));
        Check(studio.getBus("bus:/",out var bus));
        Check(bus.getChannelGroup(out var group));
        Looping=loop;
        var info=new CREATESOUNDEXINFO{cbsize=Marshal.SizeOf<CREATESOUNDEXINFO>(),length=(uint)clip.Pcm.Length,
            numchannels=clip.Channels,defaultfrequency=clip.SampleRate,format=SOUND_FORMAT.PCM16};
        Check(core.createSound(clip.Pcm,MODE.OPENMEMORY|MODE.OPENRAW|MODE.CREATESAMPLE|MODE._2D|
            (loop?MODE.LOOP_NORMAL:MODE.LOOP_OFF),ref info,out sound));
        try { Check(core.playSound(sound,group,true,out channel)); }
        catch { sound.release(); throw; }
    }
    public void Move(WorldPoint point) { }
    public void Volume(float gain)=>Check(channel.setVolume(gain));
    public void Play()=>Check(channel.setPaused(false));
    public void Release(bool fadeOut)
    {
        if(released) return;
        released=true;
        channel.stop();
        sound.release();
    }
}
