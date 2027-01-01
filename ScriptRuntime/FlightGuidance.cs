using System.Numerics;
namespace SE2ML;

internal sealed partial class GameplayWorld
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
