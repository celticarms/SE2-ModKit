using System.Numerics;

namespace SE2ML;

public sealed record FlightAttitude(WorldPoint Forward,WorldPoint Up);
internal static partial class Guidance
{
    internal static WorldPoint Add(WorldPoint a,WorldPoint b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
    internal static WorldPoint Unit(WorldPoint a)
    {
        var size=DistanceVector.Length(a);
        if(!double.IsFinite(size) || size<1e-6)throw new ArgumentException("Choose a nonzero direction.");
        return FlightMath.Scale(a,1/size);
    }
    internal static WorldPoint Cross(WorldPoint a,WorldPoint b)=>
        new(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
    internal static WorldPoint Local(GridInfo g,WorldPoint v)=>
        new(DistanceVector.Dot(v,g.Right),DistanceVector.Dot(v,g.Up),DistanceVector.Dot(v,g.Backward));
    internal static WorldPoint Error(GridInfo g,FlightAttitude goal)
    {
        var back=FlightMath.Scale(Unit(Local(g,goal.Forward)),-1);
        var right=Unit(Cross(Unit(Local(g,goal.Up)),back));
        var up=Cross(back,right);
        var q=Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            (float)right.X,(float)right.Y,(float)right.Z,0,
            (float)up.X,(float)up.Y,(float)up.Z,0,
            (float)back.X,(float)back.Y,(float)back.Z,0,
            0,0,0,1)));
        var vector=new WorldPoint(q.X,q.Y,q.Z);
        var length=DistanceVector.Length(vector);
        return length<1e-6?default:FlightMath.Scale(vector,
            Math.CopySign(2*Math.Atan2(length,Math.Abs(q.W))/length,q.W));
    }

    internal static WorldPoint Axis(int i)=>i switch{0=>new(1,0,0),1=>new(0,1,0),_=>new(0,0,1)};
    internal static double Component(WorldPoint v,int i)=>i switch{0=>v.X,1=>v.Y,_=>v.Z};
    internal static double GravityMargin(WorldPoint local,double[] acceleration)
    {
        double margin=double.PositiveInfinity;
        for(int i=0;i<3;i++)
        {
            var gravity=Component(local,i);
            if(Math.Abs(gravity)<.05)continue;
            margin=Math.Min(margin,acceleration[i*2+(gravity<0?0:1)]/Math.Abs(gravity));
        }
        return margin;
    }
}

internal sealed partial class ScriptWorld
{
    private double[] Acceleration(long[] engines,double mass)
    {
        var a=new double[6];
        foreach(long id in engines)
        {
            if(api.GetDevice(id) is not {Working:true,ThrustOverride:0,Thruster:{Direction:var d,EffectiveForce:>0} thrust})continue;
            int index=d.X!=0?0:d.Y!=0?2:4;
            a[index+(d.X+d.Y+d.Z<0?1:0)]+=thrust.EffectiveForce.Value/mass;
        }
        return a;
    }

    private sealed class NoDetourException():InvalidOperationException("No clear detour within 48 m.");
    private async Task<WorldPoint[]> Detour(GridInfo ship,WorldPoint delta,CancellationToken token)
    {
        var forward=Guidance.Unit(delta);
        var lateral=Guidance.Unit(Guidance.Cross(forward,Math.Abs(DistanceVector.Dot(forward,ship.Up))<.9?ship.Up:ship.Right));
        var vertical=Guidance.Cross(lateral,forward);
        GridInfo Shift(WorldPoint offset)=>ship with {Origin=Guidance.Add(ship.Origin,offset)};
        foreach(var distance in new[]{3,6,12,24,48})
        foreach(var axis in new[]{lateral,vertical})
        foreach(int sign in new[]{1,-1})
        {
            token.ThrowIfCancellationRequested();
            var side=FlightMath.Scale(axis,distance*sign);
            var far=Guidance.Add(delta,side);
            if(!await api.PathBlocked(ship,side,null,0,token) &&
               !await api.PathBlocked(Shift(side),delta,null,0,token) &&
               !await api.PathBlocked(Shift(far),FlightMath.Scale(side,-1),null,0,token))
                return [side,far];
        }
        throw new NoDetourException();
    }
}
