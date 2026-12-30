using System.Collections.Immutable;

namespace SE2ML;

/// <summary>A planet reported by the loaded world's tracker. Radii and world coordinates use metres.</summary>
public sealed record PlanetInfo(long EntityId,Guid Id,string Name,WorldPoint Center,
    float AverageRadius,float MaximumRadius,float AtmosphereRadius);

public sealed partial class ModContext
{
    public ImmutableArray<PlanetInfo> Planets => Session?.Planets ?? [];

    /// <summary>Closest nominal surface. Terrain height and voxel edits are excluded.</summary>
    public PlanetInfo? GetClosestPlanet(WorldPoint point)
    {
        PlanetInfo? match=null;
        double best=double.PositiveInfinity;
        foreach(var planet in Planets)
        {
            var c=planet.Center;
            double x=c.X-point.X,y=c.Y-point.Y,z=c.Z-point.Z;
            double gap=Math.Abs(Math.Sqrt(x*x+y*y+z*z)-planet.AverageRadius);
            if(gap<best) { match=planet; best=gap; }
        }
        return match;
    }
}
