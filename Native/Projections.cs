using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Extensions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly ConditionalWeakTable<ProjectionSourceComponent,Dictionary<int,long>> projectionKeys=new();
    private long nextProjection=1L<<60;
    private long nextProjectionSample;
    private const int PlacementBudget=256;
    private long nextPlacement;

    private void SampleProjections()
    {
        SampleSubparts();
        long now=Environment.TickCount64;
        if(now<nextProjectionSample) return;
        nextProjectionSample=now+500;
        var results=ImmutableDictionary.CreateBuilder<long,GridProjection>();
        try
        {
            if(Session.SessionComponents.TryGet<GridProjectionsSessionComponent>() is not { } service) return;
            var viewer=LocalIdentity();
            // Walk one bounded window across all attached plans. Rebuild every block sample
            // from scratch so moved blocks and identity changes never inherit old approvals.
            long cursor=0;
            long end=nextPlacement+PlacementBudget;
            bool canCheck=viewer.IsValid();
            foreach(var item in service.Projections)
            {
                try
                {
                    if(item.Source is not { } source || service.TryGetParentGrid(source) is not { } host ||
                        !grids.TryGetValue(host,out var key) || !entityGrids.ContainsKey(key.Id) ||
                        item.CurrentProjection is not { } bundle || !item.Entity.Data.TryGet(out WorldTransform pivot)) continue;
                    var roots=bundle.RootBuilders;
                    for(int index=0;index<roots.Length;index++)
                    {
                        var root=roots[index];
                        if(root.GetChildren() is not { } children) continue;
                        var blocks=ImmutableArray.CreateBuilder<ProjectedBlock>();
                        var bounds=BoundingBoxI.CreateInvalid();
                        foreach(var builder in children.Values)
                        {
                            if(builder.Definition.Definitions.OfType<CubeBlockDefinition>().FirstOrDefault() is not { } def) continue;
                            var local=builder.GetChildTransform();
                            var (box,orientation)=def.ComputeBlockBoundsAndRotation(local);
                            var occupied=ImmutableArray.CreateBuilder<CellBounds>();
                            foreach(var part in def.GetTransformedOccupiedCellGroups(local)) occupied.Add(Cells(part));
                            var geometry=new BlockGeometry(Cell(Base6Directions.IntDirections[(int)orientation.Forward]),
                                Cell(Base6Directions.IntDirections[(int)orientation.Up]),occupied.ToImmutable());
                            bounds.Include(box);
                            string? result=null;
                            if(canCheck && occupied.Count!=0)
                            {
                                long slot=cursor++;
                                if(slot>=nextPlacement && slot<end)
                                {
                                    try
                                    {
                                        var cell=occupied[0].Min;
                                        if(item.TryGetBlockAt(index,new Vector3I(cell.X,cell.Y,cell.Z)) is { } path &&
                                            ReferenceEquals(source.TryGetOB(path),builder))
                                            result=service.CanMaterializeBlock(source,path,viewer).ToString();
                                    }
                                    catch(Exception ex) { Report(ex); }
                                }
                            }
                            blocks.Add(new(def.Guid,Cells(box),geometry,result));
                        }
                        if(blocks.Count==0) continue;
                        var ids=projectionKeys.GetOrCreateValue(source);
                        if(!ids.TryGetValue(index,out long id)) ids[index]=id=++nextProjection;
                        // The blueprint root is relative to its projection source in this world.
                        MatrixD world=bundle.GetWorldTransform(index,pivot);
                        var preview=new GridInfo(id,"SE2 Projection",Cells(bounds),blocks.Count,null,
                            Point(world.Translation),Point(world.Right),Point(world.Up),Point(world.Backward));
                        results[id]=new(id,key.Id,preview,blocks.ToImmutable());
                    }
                }
                catch(Exception e) { Report(e); }
            }
            nextPlacement=cursor>end ? end : 0;
        }
        catch(Exception e) { Report(e); }
        finally { Volatile.Write(ref ProjectionAccess.Current,results.ToImmutable()); }
    }
}
