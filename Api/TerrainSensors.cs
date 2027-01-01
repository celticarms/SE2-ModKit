namespace SE2ML;

internal static partial class Guidance
{
    internal static IEnumerable<WorldPoint> LandingSites(GridInfo ship)
    {
        yield return default;
        foreach(int radius in new[]{4,8,12})
        foreach(var axis in new[]{ship.Right,ship.Backward})
        foreach(int sign in new[]{1,-1})yield return FlightMath.Scale(axis,radius*sign);
    }

    internal static double? TerrainConsensus(double? storage,double? surface)
    {
        if(storage is not (>=0 and <=100) || surface is not (>=0 and <=100) ||
           Math.Abs(storage.Value-surface.Value)>2)return null;
        return Math.Min(storage.Value,surface.Value);
    }
}

public sealed partial class ModContext
{
    internal async Task<double> SurfaceGapAsync(GridInfo ship,PlanetInfo planet,WorldPoint bottom,
        WorldPoint up,bool landing,CancellationToken ct)
    {
        bool Self(CollisionHit h)=>h.EntityId==ship.EntityId ||
            h.EntityId is >0 && GetBlock(h.EntityId.Value)?.GridId==ship.Id;
        bool Solid(CollisionHit h)=>h.EntityId==planet.EntityId || h.EntityId is long id &&
            GetGrid(id<0?-id:GetBlock(id)?.GridId??0)?.IsStatic==true;
        double head=landing?1:32;
        var from=Guidance.Add(bottom,FlightMath.Scale(up,head));
        var end=DistanceVector.Sub(bottom,FlightMath.Scale(up,100));
        double obstacle=double.PositiveInfinity;
        for(int attempt=0;attempt<3;attempt++)
        {
            var hits=await CastRayAsync(from,end,ct);
            foreach(var hit in hits)
            {
                if(Self(hit))continue;
                if(Solid(hit))return Math.Min(obstacle,hit.Distance-head);
                if(landing)throw new InvalidOperationException("Landing surface is obstructed.");
                // Traffic and vegetation raise cruise clearance but never qualify as ground.
                obstacle=Math.Min(obstacle,hit.Distance-head);
            }
            if(attempt<2)await Task.Delay(50,ct);
        }
        if(!landing && VoxelMaps.FirstOrDefault(m=>m.PlanetId==planet.Id) is {} map &&
           GetPlanetSurface(planet.Id,bottom) is {} radial &&
           IntersectVoxels(map.Id,from,end) is {} line &&
           Guidance.TerrainConsensus(line.EntryDistance-head,
               DistanceVector.Dot(DistanceVector.Sub(bottom,radial.Surface),up)) is double fallback)
            return Math.Min(obstacle,fallback);
        throw new InvalidOperationException("No confirmed ground or static pad beneath supports.");
    }
}
