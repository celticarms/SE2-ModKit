using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // The engine owns all mutable components. Publish only immutable values to mods.
    private sealed class TrackedGrid(CubeGridComponent grid)
    {
        internal readonly CubeGridComponent Grid=grid;
        internal readonly GridPhysicsComponent? Physics=grid.Entity.Components.OfType<GridPhysicsComponent>().FirstOrDefault();
        internal int Count;
        internal bool? LastStatic;
    }
    private readonly Dictionary<long,TrackedGrid> entityGrids=new();

    // Wait for the new grid's block notifications before exposing its ID to scripts.
    private readonly Dictionary<GridSplit,long> pendingSplits=new();
    private readonly GridMergeDetector gridMerges=new();

    private void ObserveTransfer(BlockInfo block,Entity entity,bool added)
    {
        if(closed || !entityGrids.TryGetValue(block.GridId,out var grid)) return;
        var piece=GridMergeDetector.Piece.Capture(block,entity,
            EntityAccess.Grids.GetValueOrDefault(block.GridId),EntityAccess.Geometry.GetValueOrDefault(block.Id));
        // Added runs after binding. Removed runs before the geometry and grid index are retired.
        gridMerges.Record(piece,added ? grid.Count-1 : grid.Count,added,Environment.TickCount64);
    }
    private void GridSpawned(Entity source,Entity child)
    {
        if(closed) return;
        try
        {
            if(source.TryGet<CubeGridComponent>() is not { } parent ||
                !grids.TryGetValue(parent,out var key) || child.TryGet<CubeGridComponent>() is not { } spawned) return;
            long id=grids.GetValue(spawned,_=>new GridKey(++nextGrid)).Id;
            if(key.Id!=id) pendingSplits[new(key.Id,id)]=Environment.TickCount64+2000;
        }
        catch(Exception e) { Report(e); }
    }

    private void StopWatchingGrid(TrackedGrid entry)
    {
        try { CubeGridComponent.SplitGridSpawnedSignal.Unsubscribe(entry.Grid.Entity,GridSpawned); }
        catch(Exception e) { Report(e); }
    }

    private readonly Dictionary<long,BlockCondition> pendingIntegrity=new();
    private void PublishGridChanges()
    {
        if(pendingIntegrity.Count>0)
        {
            var changed=pendingIntegrity.ToArray();
            pendingIntegrity.Clear();
            foreach(var (id,previous) in changed)
                if(EntityAccess.Conditions.TryGetValue(id,out var current) && previous!=current)
                {
                    var change=new BlockIntegrityChange(id,previous,current);
                    ModManager.Dispatch(context=>context.Publish(change));
                }
        }
        foreach(var (id,entry) in entityGrids)
        {
            if(!EntityAccess.Grids.TryGetValue(id,out var grid) || grid.IsStatic is not bool current) continue;
            bool? previous=entry.LastStatic;
            entry.LastStatic=current;
            if(previous.HasValue && previous!=current)
            {
                var change=new GridStaticChange(id,current);
                ModManager.Dispatch(context=>context.Publish(change));
            }
        }
        foreach(var merge in gridMerges.Sample(Environment.TickCount64,id=>entityGrids.GetValueOrDefault(id)?.Count ?? 0))
            ModManager.Dispatch(context=>context.Publish(merge));
        if(pendingSplits.Count==0) return;
        foreach(var (split,deadline) in pendingSplits.ToArray())
        {
            bool ready=entityGrids.ContainsKey(split.OriginalGridId) && entityGrids.ContainsKey(split.NewGridId);
            if(!ready && Environment.TickCount64<deadline) continue;
            pendingSplits.Remove(split);
            if(ready) ModManager.Dispatch(context=>context.Publish(split));
        }
    }

    private static GridCell Cell(Vector3I p) => new(p.X,p.Y,p.Z);
    private static WorldPoint Point(Vector3D p) => new(p.X,p.Y,p.Z);
    private static CellBounds Cells(BoundingBoxI bounds) => new(Cell(bounds.Min),Cell(bounds.Max));

    private void TrackEntity(CubeBlockComponent block,long blockId)
    {
        try
        {
            long id=grids.GetValue(block.Grid,_=>new GridKey(++nextGrid)).Id;
            if(!entityGrids.TryGetValue(id,out var entry)) entityGrids[id]=entry=new(block.Grid);
            entry.Count++;
            if(entry.Count==1)
            {
                try { CubeGridComponent.SplitGridSpawnedSignal.Subscribe(block.Grid.Entity,GridSpawned); }
                catch(Exception e) { Report(e); }
            }
            if(entry.Count==1 || watchingGrids) SampleGrid(id,entry);

            EntityAccess.Conditions[blockId]=new(block.BuildProgress,block.HealthIntegrity,block.AbsoluteHealth);
            CubeBlockComponent.BuildProgressProperty.Subscribe(block.Entity,BuildChanged);
            CubeBlockComponent.HealthIntegrityProperty.Subscribe(block.Entity,HealthChanged);
            var orientation=block.BlockOrientation;
            var occupied=ImmutableArray.CreateBuilder<CellBounds>();
            foreach(var group in block.GetTransformedOccupiedCellGroups()) occupied.Add(Cells(group));
            EntityAccess.Geometry[blockId]=new(Cell(Base6Directions.IntDirections[(int)orientation.Forward]),
                Cell(Base6Directions.IntDirections[(int)orientation.Up]),occupied.ToImmutable());
            TrackRayCells(blockId,id,EntityAccess.Geometry[blockId]);
        }
        catch(Exception e) { Report(e); }
    }

    private void BuildChanged(Entity entity,in float progress) => ConditionChanged(entity,progress,null);
    private void HealthChanged(Entity entity,in float health) => ConditionChanged(entity,null,health);

    private void ConditionChanged(Entity entity,float? progress,float? health)
    {
        if(closed) return;
        try
        {
            foreach(var component in entity.Components)
                if(component is CubeBlockComponent block && ids.TryGetValue(block,out long id))
                {
                    if(EntityAccess.Conditions.TryGetValue(id,out var previous)) pendingIntegrity.TryAdd(id,previous);
                    EntityAccess.Conditions[id]=new(progress ?? block.BuildProgress,health ?? block.HealthIntegrity,block.AbsoluteHealth);
                }
        }
        catch(Exception e) { Report(e); }
    }

    private void DetachCondition(CubeBlockComponent block)
    {
        try
        {
            CubeBlockComponent.BuildProgressProperty.Unsubscribe(block.Entity,BuildChanged);
            CubeBlockComponent.HealthIntegrityProperty.Unsubscribe(block.Entity,HealthChanged);
        }
        catch(Exception e) { Report(e); }
    }

    private void ForgetEntity(BlockInfo info)
    {
        ForgetRayCells(info.Id);
        EntityAccess.Geometry.TryRemove(info.Id,out _);
        pendingIntegrity.Remove(info.Id);
        EntityAccess.Conditions.TryRemove(info.Id,out _);
        if(!entityGrids.TryGetValue(info.GridId,out var entry)) return;
        if(--entry.Count==0)
        {
            StopWatchingGrid(entry);
            entityGrids.Remove(info.GridId);
            EntityAccess.Grids.TryRemove(info.GridId,out _);
        }
        else SampleGrid(info.GridId,entry);
    }

    private void SampleGrid(long id,TrackedGrid entry)
    {
        try
        {
            var grid=entry.Grid;
            MatrixD matrix=grid.GetWorldTransform(Vector3I.Zero);
            var planes=grid.Entity.TryGet<BuildingInfoComponent>()?.SymmetryData?.SymmetryPlanes;
            static int? Plane(int? axis)=>axis==int.MaxValue ? null : axis;
            var snapshot=new GridInfo(id,grid.DisplayName.ToString(),Cells(grid.CubeBlockStorage.Boundary),
                grid.CubeBlockStorage.CubeBlockCount,entry.Physics==null ? null : entry.Physics.GridMotionType==BodyArgs.Motion.Static,
                Point(matrix.Translation),Point(matrix.Right),Point(matrix.Up),Point(matrix.Backward))
            {
                TargetLock=ReadTargetLock(grid),
                Symmetry=new(Plane(planes?.X),Plane(planes?.Y),Plane(planes?.Z)),
                Physics=entry.Physics==null ? null :
                    gridBodies.Read(Session.SessionComponents,grid.Entity,entry.Physics.GridMotionType,DryMass)
            };
            entry.LastStatic ??= snapshot.IsStatic;
            if(!EntityAccess.Grids.TryGetValue(id,out var previous) || previous!=snapshot) EntityAccess.Grids[id]=snapshot;
        }
        catch(Exception e) { EntityAccess.Grids.TryRemove(id,out _); Report(e); }
    }

    private bool watchingGrids;
    private async Task RefreshGrids()
    {
        watchingGrids=true;
        var scene=Session.Scene;
        try
        {
            while(!closed)
            {
                await Task.Delay(100).ConfigureAwait(false);
                if(closed) return;
                await scene.MoveToDCS();
                if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading) return;
                CheckSaveKey();
                ApplyMassEdits();
                foreach(var (id,entry) in entityGrids) SampleGrid(id,entry);
                SampleHudBlock();
                SampleWorldRules();
                SampleWeather();
                SampleGravityFields();
                SampleOwners();
                SampleConnections();
                SampleTerminalGroups();
                SampleProjections();
                PublishGridChanges();
                SampleTextSurfaces();
            }
        }
        catch(Exception e) { if(!closed) Report(e); }
    }
}
