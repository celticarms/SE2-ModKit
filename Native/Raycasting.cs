using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static void TrackRayCells(long id,long gridId,BlockGeometry geometry) => RayIndex.Track(id,gridId,geometry);
    private static void ForgetRayCells(long id) => RayIndex.Forget(id);

    private long? RayEntity(DEntity body)
    {
        if(body.IsEmpty) return null;
        var entity=Entity.TryGetFromDataEntity(new DEntityContext(Session.Scene,body));
        if(entity==null) return null;
        if(FloatingObjectId(entity) is long dropId) return dropId;
        foreach(var part in entity.Components)
        {
            if(part is CubeGridComponent grid && grids.TryGetValue(grid,out var key)) return -key.Id;
            if(part is CubeBlockComponent block && ids.TryGetValue(block,out long id)) return id;
            if(part is VoxelPlanetComponent planet)
                return ClientAccess.Current?.Session.Planets.FirstOrDefault(p=>p.Id==planet.Id)?.EntityId;
            if(part is VoxelStorageComponentBase && voxelIds.TryGetValue(entity,out var map))return map;
        }
        return null;
    }

    private async Task<ImmutableArray<CollisionHit>> QueryScene(WorldPoint from,WorldPoint to,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) throw new InvalidOperationException("The scene has closed.");
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading)
            throw new InvalidOperationException("Server simulation unavailable.");
        var physics=Session.SessionComponents.Components.OfType<IPhysics>().FirstOrDefault() ??
            throw new NotSupportedException("The current scene has no physics service.");
        return QueryPhysics(physics,from,to);
    }

    private ImmutableArray<CollisionHit> QueryPhysics(IPhysics physics,WorldPoint from,WorldPoint to)
    {
        var distance=RayIndex.Length(from,to);
        if(distance<1e-6 || distance>float.MaxValue) throw new ArgumentOutOfRangeException(nameof(to));
        var ray=RayCastArgs.CreateFromTo(new Vector3D(from.X,from.Y,from.Z),new Vector3D(to.X,to.Y,to.Z));
        try
        {
            var buffer=new Buffer<SweepQueryHit>(Allocator.Heap,"SE2ML.CastRay");
            try
            {
                physics.CastRay(buffer.GetReference(),in ray,CollisionPreset.Default);
                var results=ImmutableArray.CreateBuilder<CollisionHit>(buffer.Count);
                for(int i=0;i<buffer.Count;i++)
                {
                    var hit=buffer[i];
                    double t=hit.Fraction;
                    if(!double.IsFinite(t) || t<0 || t>1) continue;
                    string? layer=!hit.Body.IsEmpty && physics.TryGetEntityLayer(hit.Body,out var name) ? name.String : null;
                    var normal=hit.Normal;
                    results.Add(new(RayEntity(hit.Body),Point(hit.Position),new(normal.X,normal.Y,normal.Z),t,t*distance,layer));
                }
                results.Sort((a,b)=>a.Fraction.CompareTo(b.Fraction));
                return results.ToImmutable();
            }
            finally { buffer.Dispose(); }
        }
        finally { ray.Dispose(); }
    }
}
