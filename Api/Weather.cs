using System.Collections.Immutable;

namespace SE2ML;

/// <summary>One sampled storm. Distances are metres. Elapsed time uses simulation time.</summary>
public sealed record WeatherArea(long Id,Guid? PlanetId,string Name,WorldPoint Center,double Radius,
    TimeSpan Elapsed,TimeSpan Duration,float TemporalIntensity)
{
    public float? SolarOutputModifier { get; init; }
    public float? WindIntensityModifier { get; init; }
    public float? WindSpeed { get; init; }

    public float IntensityAt(WorldPoint point)
    {
        if(!double.IsFinite(Radius) || Radius<=0 || !float.IsFinite(TemporalIntensity) ||
            Elapsed<TimeSpan.Zero || Elapsed>=Duration) return 0;
        var dx=point.X-Center.X;
        var dy=point.Y-Center.Y;
        var dz=point.Z-Center.Z;
        double distance=Math.Sqrt(dx*dx+dy*dy+dz*dz);
        if(!(distance<Radius)) return 0;
        // SE2's weather resource radius has cubic falloff and a separate temporal fade.
        return Math.Clamp(TemporalIntensity,0,1)*(float)(1-Math.Pow(distance/Radius,3));
    }
}

internal static class WeatherAccess
{
    internal static volatile WeatherArea[] Current=[];
    internal static Func<long,WorldPoint,long,CancellationToken,Task<bool>>? Remove;
    internal static WeatherArea? Find(WorldPoint point,IEnumerable<WeatherArea> areas,long? id=null)
    {
        WeatherArea? best=null;
        float peak=0;
        foreach(var area in areas)
        {
            if(id!=null && area.Id!=id) continue;
            var level=area.IntensityAt(point);
            if(level>peak || (best!=null && level==peak && area.Id<best.Id))
                (best,peak)=(area,level);
        }
        return best;
    }
}

public sealed partial class ModContext
{
    public ImmutableArray<WeatherArea> WeatherEvents=>JobStopping.IsCancellationRequested ? [] :
        ImmutableArray.CreateRange(WeatherAccess.Current);
    public WeatherArea? WeatherAt(WorldPoint point,long? eventId=null)=>JobStopping.IsCancellationRequested ?
        null : WeatherAccess.Find(point,WeatherAccess.Current,eventId);

    /// <summary>Remove a single local creative weather event, rechecking its identity and position on the server.</summary>
    public async Task<bool> RemoveWeatherAsync(WorldPoint point,long? eventId=null,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var world=JobStopping;
        if(world.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player } || player==0 ||
            WorldRules is not { PersonalCreative:true } rules || rules.LocalIdentity!=player ||
            WeatherAt(point,eventId) is not { } area || Volatile.Read(ref WeatherAccess.Remove) is not { } remove)
            return false;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,cancellationToken);
        return await remove(area.Id,point,player,linked.Token).ConfigureAwait(false) && !world.IsCancellationRequested;
    }
}
