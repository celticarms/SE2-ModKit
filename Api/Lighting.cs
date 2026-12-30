using System.Diagnostics;

namespace SE2ML;

/// <summary>Time in seconds, linear travel in metres and rotation about the translator axis in degrees.</summary>
public readonly record struct SignalKey(double Seconds,HudColor Color,float Brightness,float Travel=0,float Degrees=0);

public sealed class SignalSequence
{
    private readonly SignalKey[] keys;
    public double Duration=>keys[^1].Seconds;
    public SignalSequence(params SignalKey[] frames)
    {
        if(frames is not {Length:>=2 and <=256} || frames[0].Seconds!=0)
            throw new ArgumentException("Start at zero with 2–256 keys.");
        keys=(SignalKey[])frames.Clone();
        for(int i=0;i<keys.Length;i++){
            var k=keys[i];
            if(!double.IsFinite(k.Seconds) || k.Seconds>86400 || i>0 && k.Seconds-keys[i-1].Seconds<.001 ||
                k.Brightness is not (>=0 and <=1) || k.Travel is not (>=0 and <=5) || !float.IsFinite(k.Degrees))
                throw new ArgumentException("Check time, brightness, travel and rotation.");
        }
    }
    public SignalKey Sample(double seconds)
    {
        if(!double.IsFinite(seconds) || seconds<0)throw new ArgumentOutOfRangeException(nameof(seconds));
        seconds=Math.Min(seconds,Duration);
        int i=1;
        while(i<keys.Length-1 && keys[i].Seconds<seconds)i++;
        var a=keys[i-1];var b=keys[i];
        var f=(seconds-a.Seconds)/(b.Seconds-a.Seconds);
        float Mix(float x,float y)=>(float)(x*(1-f)+y*f);
        byte Channel(byte x,byte y)=>(byte)Math.Round(Mix(x,y));
        return new(seconds,new(Channel(a.Color.R,b.Color.R),Channel(a.Color.G,b.Color.G),
            Channel(a.Color.B,b.Color.B),Channel(a.Color.A,b.Color.A)),
            Mix(a.Brightness,b.Brightness),Mix(a.Travel,b.Travel),Mix(a.Degrees,b.Degrees));
    }
}

public sealed partial class Block
{
    /// <summary>Animate an editable native lamp at up to ten writes per second. Restore its original setting on stop.</summary>
    public async Task<bool> PlayLampAsync(SignalSequence sequence,bool loop=false,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        if(context.GetDevice(Id)?.Light is not {} lamp)return false;
        var clock=Stopwatch.StartNew();
        bool applied=false,restored=false;
        try{
            while(true){
                active.Token.ThrowIfCancellationRequested();
                var seconds=clock.Elapsed.TotalSeconds;
                var k=sequence.Sample(loop?seconds%sequence.Duration:seconds);
                if(!await TrySetLightAsync(new(k.Color,k.Brightness*lamp.Spec.MaximumBrightness),active.Token).ConfigureAwait(false))
                    return false;
                applied=true;
                if(!loop && seconds>=sequence.Duration)break;
                await Task.Delay(100,active.Token).ConfigureAwait(false);
            }
        }finally{
            if(applied && !world.IsCancellationRequested && Exists)
                restored=await TrySetLightAsync(new(lamp.Color,lamp.Brightness),world).ConfigureAwait(false);
        }
        return restored;
    }

    /// <summary>Drive a local indicator, translator, or both. Supply a cancellation token for looping playback.</summary>
    public async Task<bool> PlaySignalAsync(SignalSequence sequence,string? part,Guid? animation=null,
        bool loop=false,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        if(part==null && animation==null)throw new ArgumentException("Choose an indicator or tool.");
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        bool lit=false;
        var clock=Stopwatch.StartNew();
        try{
            while(true){
                active.Token.ThrowIfCancellationRequested();
                if(!Exists)return false;
                var seconds=clock.Elapsed.TotalSeconds;
                var k=sequence.Sample(loop?seconds%sequence.Duration:seconds);
                if(part!=null){
                    if(!context.TrySetEmissive(Id,part,new(k.Color,k.Brightness)))return false;
                    lit=true;
                }
                if(animation is Guid id && !context.TrySetToolPose(Id,id,k.Travel,k.Degrees))return false;
                if(!loop && seconds>=sequence.Duration)return true;
                await Task.Delay(33,active.Token).ConfigureAwait(false);
            }
        }finally{
            if(lit)context.TrySetEmissive(Id,part!,null);
        }
    }
}
