using System.Collections.Frozen;
using System.Reflection;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly DefinitionEdits massEdits=new();
    private readonly Dictionary<Guid,DefinitionValue<CubeBlockDefinition>> massTargets=[];
    private Action<CubeBlockDefinition,float>? writeMass;
    private Func<GridMassComputerComponent,CubeBlockComponent,bool>? tracksMass;

    private SessionInfo WithMassEdits(SessionInfo info,Dictionary<Guid,BlockDefinitionInfo> definitions)
    {
        if(!info.LocalOnly || definitions.Count==0) return info;
        try
        {
            writeMass=typeof(CubeBlockDefinition).GetProperty(nameof(CubeBlockDefinition.Mass))?.GetSetMethod(true)?
                .CreateDelegate<Action<CubeBlockDefinition,float>>();
            tracksMass=typeof(GridMassComputerComponent).GetMethod("IsTracked",
                BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CubeBlockComponent)],null)?
                .CreateDelegate<Func<GridMassComputerComponent,CubeBlockComponent,bool>>();
            if(writeMass!=null && tracksMass!=null) return info with { MassEdits=massEdits };
            LoaderRuntime.Log("Block mass edits unavailable on this game build.");
        }
        catch(Exception ex) { Report(ex); }
        return info;
    }

    private void ApplyMassEdits()
    {
        if(writeMass==null || tracksMass==null || ClientAccess.Current?.Session is not
            { LocalOnly:true,IsServer:true,IsDedicated:false } session || session.MassEdits!=massEdits) return;
        try { CommitMassEdits(); }
        catch(Exception ex) { Report(ex); }
    }

    private void CommitMassEdits()
    {
        if(writeMass==null || tracksMass==null) return;
        var changes=massEdits.TakeChanges();
        if(changes.Length==0) return;
        var catalog=ClientAccess.Definitions;
        var values=new Dictionary<Guid,BlockDefinitionInfo>();
        var changed=new HashSet<CubeBlockDefinition>(ReferenceEqualityComparer.Instance);
        foreach(var (id,requested) in changes)
        {
            try
            {
                if(!catalog.TryGetValue(id,out var sample) ||
                    !Singleton<DefinitionManager>.Instance.TryGetDefinition<CubeBlockDefinition>(id,out var definition))
                    throw new InvalidOperationException("Definition unavailable.");
                if(!massTargets.TryGetValue(id,out var target))
                {
                    if(requested==null) continue;
                    if(definition.Mass!=sample.Mass) throw new InvalidOperationException("External mass change.");
                    target=new(definition,static def=>def.Mass,writeMass);
                    massTargets.Add(id,target);
                }
                if(!ReferenceEquals(target.Target,definition) || !target.Apply(requested))
                    throw new InvalidOperationException("Definition changed outside SE2ML.");
                if(requested==null) massTargets.Remove(id);
                if(definition.Mass==sample.Mass) continue;
                values.Add(id,sample with { Mass=definition.Mass });
                changed.Add(definition);
            }
            catch(Exception ex)
            {
                massEdits.Reject(id);
                LoaderRuntime.Log($"Mass edit declined for {id}: {ex.Message}");
                if(massTargets.Remove(id,out var prior))
                {
                    try { prior.Apply(null); }
                    catch(Exception restore) { Report(restore); }
                }
                if(catalog.TryGetValue(id,out var old) && prior!=null)
                    values[id]=old with { Mass=prior.Target.Mass };
            }
        }
        if(values.Count==0) return;
        // Update immutable samples once per batch. New blocks pick up the definition on insertion.
        ClientAccess.Definitions=catalog.Values.Select(info=>values.GetValueOrDefault(info.Id,info))
            .ToFrozenDictionary(info=>info.Id);
        foreach(var block in ids.Keys)
        {
            try
            {
                if(!changed.Contains(block.Definition) || block.Grid is not { GridClosing:false } grid ||
                    grid.Entity.TryGet<GridMassComputerComponent>() is not { } computer ||
                    !tracksMass(computer,block)) continue;
                computer.OnBlockMassChanged(block);
                hulls.Remove(grid);
            }
            catch(Exception ex) { Report(ex); }
        }
    }

    private void CloseMassEdits()
    {
        massEdits.Close();
        // Definitions outlive the scene. Never enqueue physics work on a closing grid.
        foreach(var target in massTargets.Values)
            try { target.Apply(null); }
            catch(Exception ex) { Report(ex); }
        massTargets.Clear();
    }
}

public sealed partial class ClientObserver
{
    private readonly DefinitionEdits placementEdits=new();
    private readonly Dictionary<Guid,DefinitionValue<BlockPlacerEntityComponentDefinition>> placementTargets=[];
    private Action<BlockPlacerEntityComponentDefinition,float>? writeMinimum;
    private Action<BlockPlacerEntityComponent,ActiveBundleData,Quaternion>? refreshDistance;
    private bool checkedPlacement;

    private void InitializePlacementEdits()
    {
        if(checkedPlacement) return;
        checkedPlacement=true;
        var definition=typeof(BlockPlacerEntityComponentDefinition);
        writeMinimum=definition.GetProperty(nameof(BlockPlacerEntityComponentDefinition.MinBuildDistance))?
            .GetSetMethod(true)?.CreateDelegate<Action<BlockPlacerEntityComponentDefinition,float>>();
        refreshDistance=typeof(BlockPlacerEntityComponent).GetMethod("UpdateBuildDistanceLimits",
            BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(ActiveBundleData),typeof(Quaternion)],null)?
            .CreateDelegate<Action<BlockPlacerEntityComponent,ActiveBundleData,Quaternion>>();
    }

    private void UpdatePlacementEdits(BlockPlacerEntityComponent? placer,bool local)
    {
        if(!local || writeMinimum==null || refreshDistance==null) return;
        foreach(var (key,value) in placementEdits.TakeChanges())
        {
            try
            {
                if(!placementTargets.TryGetValue(key,out var target))
                {
                    if(value==null) continue;
                    if(placer?.Definition.Guid!=key)
                    {
                        WarnBuilder(new InvalidOperationException("The active tool changed before the edit."));
                        placementEdits.Reject(key);
                        continue;
                    }
                    target=new(placer.Definition,static def=>def.MinBuildDistance,writeMinimum);
                    placementTargets.Add(key,target);
                }
                if(!target.Apply(value)) throw new InvalidOperationException("Placement definition changed externally.");
                if(value==null) placementTargets.Remove(key);
                if(placer?.Definition==target.Target && placer.ActivePrefab is { } prefab)
                    refreshDistance(placer,prefab,placer.BlockRotation);
            }
            catch(Exception ex)
            {
                placementEdits.Reject(key);
                if(placementTargets.Remove(key,out var target)) target.Apply(null);
                WarnBuilder(ex);
            }
        }
    }

    private void ClosePlacementEdits()
    {
        placementEdits.Close();
        foreach(var target in placementTargets.Values)
            try { target.Apply(null); }
            catch(Exception ex) { WarnBuilder(ex); }
        placementTargets.Clear();
    }
}
