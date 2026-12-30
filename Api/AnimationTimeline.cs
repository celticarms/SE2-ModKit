using System;
using System.Globalization;
using System.Linq;

namespace SE2ML;

public readonly record struct AnimationKey(double Seconds,float Travel,float Light);

/// <summary>Looping local displacement in metres and normalized brightness, with linear interpolation.</summary>
public sealed class AnimationTimeline
{
    private readonly AnimationKey[] keys;
    public IReadOnlyList<AnimationKey> Keys=>Array.AsReadOnly(keys);
    public double Duration => keys[^1].Seconds;
    public AnimationTimeline(params AnimationKey[] frames)
    {
        if(frames is not {Length: >=2 and <=256} || frames[0].Seconds!=0)
            throw new ArgumentException("Start at zero and supply 2–256 keys.");
        keys=(AnimationKey[])frames.Clone();
        for(int i=0;i<keys.Length;i++){
            var k=keys[i];
            if(!double.IsFinite(k.Seconds)||k.Seconds>86400 || (i>0 && k.Seconds-keys[i-1].Seconds<.000001)
                || !float.IsFinite(k.Travel) || k.Light is not (>=0 and <=1))
                throw new ArgumentException("Use increasing times up to 86400 seconds, finite travel and brightness from 0 to 1.");
        }
    }
    public static AnimationTimeline Parse(string text)=>new(text.Split(';',StringSplitOptions.TrimEntries).Select(row=>{
        var a=row.Split(',');
        if(a.Length!=3)throw new FormatException("Each key needs seconds, travel, light.");
        var c=CultureInfo.InvariantCulture;
        return new AnimationKey(double.Parse(a[0],c),float.Parse(a[1],c),float.Parse(a[2],c));
    }).ToArray());
    public AnimationKey Sample(double seconds,bool loop=true)
    {
        if(!double.IsFinite(seconds)||seconds<0)throw new ArgumentOutOfRangeException(nameof(seconds));
        double t=loop?seconds%Duration:Math.Min(seconds,Duration);
        int i=1;
        while(i<keys.Length-1 && t>keys[i].Seconds)i++;
        var a=keys[i-1];
        var b=keys[i];
        double f=(t-a.Seconds)/(b.Seconds-a.Seconds);
        return new(t,(float)((1-f)*a.Travel+f*b.Travel),(float)((1-f)*a.Light+f*b.Light));
    }
}
