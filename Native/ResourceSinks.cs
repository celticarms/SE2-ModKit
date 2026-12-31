using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Units;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,(CubeBlockComponent Block,IResourceNode[] Sources)> resources=[];
    private readonly Dictionary<long,(CancellationToken Owner,FixedPoint Original,FixedPoint Written)> demandChanges=[];
    private ResourceTypeDefinition[] resourceTypes=[];
    private readonly Dictionary<Guid,StringId> resourceKeys=[];

    private void OpenResourceSinks()
    {
        Volatile.Write(ref ResourceAccess.Request,RequestInput);
        try
        {
            var defs=Singleton<DefinitionManager>.Instance;
            resourceTypes=defs.GetDefinitionsOfTypeAndDescendants<ResourceTypeDefinition>().ToArray();
            Volatile.Write(ref FlowAccess.Kinds,resourceTypes.Select(t=>new ResourceKind(t.Guid,ResourceName(t),
                t.FlowRateUnits==Unit.Kilowatts?"MW":t.FlowRateUnits.ToString(),t.RequiresConveyors)).ToArray());
            foreach(var def in defs.GetDefinitionsOfTypeAndDescendants<PowerableBlockDefinition>())
                if(def.ConsumedResource.HasValue)
                    ResourceAccess.Priorities[def.Guid]=def.ConsumptionPriority.Priority;
        }
        catch(Exception ex) { Report(ex); }
    }

    private void ForgetResources(long id)
    {
        FlowAccess.Blocks.TryRemove(id,out _);
        resources.Remove(id);
        PowerOutputAccess.Current.TryRemove(id,out _);
        demandChanges.Remove(id);
        ResourceAccess.Inputs.TryRemove(id,out _);
    }

    private void CloseResourceSinks()
    {
        FlowAccess.Blocks.Clear();
        Volatile.Write(ref FlowAccess.Kinds,[]);
        ResourceAccess.Reset();
        PowerOutputAccess.Current.Clear();
        resources.Clear();
        demandChanges.Clear();
        resourceTypes=[];
        resourceKeys.Clear();
    }

    private static string ResourceName(ResourceTypeDefinition type)
    {
        if(type.FlowRateUnits==Unit.Kilowatts) return "Electricity";
        var name=type.Name.TextId.String;
        return name.StartsWith("Resource",StringComparison.Ordinal) ? name[8..] : name;
    }

    private static float Rate(ResourceTypeDefinition type,FixedPoint value)=>
        (float)value/(type.FlowRateUnits==Unit.Kilowatts ? 1000f : 1f);

    private void TrackResources(CubeBlockComponent block,long id)
    {
        var sources=block.Entity.Components.OfType<IResourceNode>().ToArray();
        if(sources.Length==0 && block is not PowerableBlockComponent { Definition.ConsumedResource:not null }) return;
        resources[id]=(block,sources);
        SampleInputs(id,block,sources);
    }

    private void SampleInputs(long id,CubeBlockComponent block,IResourceNode[] sources)
    {
        var power=block as PowerableBlockComponent;
        var primary=power?.Definition.ConsumedResource;
        var buffer=new Buffer<ResourceNodeData>(Allocator.Pool,"SE2ML.ResourceInputs");
        try
        {
            foreach(var source in sources) source.GetResources(buffer.GetReference());
            var readings=new List<ResourceInput>();
            List<ResourceOutput>? outputs=null;
            PowerOutput? output=null;
            foreach(var data in buffer.ReadOnlyData)
            {
                var type=data.Resource;
                if(!data.IsConsumer)
                {
                    (outputs??=[]).Add(new(type.Guid,ResourceName(type),Rate(type,data.Current),
                        Rate(type,data.CurrentMax),Rate(type,data.TheoreticalMax)));
                    if(type.FlowRateUnits==Unit.Kilowatts)
                    {
                        var total=output.GetValueOrDefault();
                        output=new(total.CurrentMW+Rate(type,data.Current),
                            total.AvailableMW+Rate(type,data.CurrentMax),total.RatedMW+Rate(type,data.TheoreticalMax));
                    }
                    continue;
                }
                var key=ResourceName(type);
                var required=Rate(type,data.CurrentMax);
                var current=Rate(type,data.Current);
                var max=Math.Max(required,Rate(type,data.TheoreticalMax));
                int index=readings.FindIndex(x=>x.Resource==key);
                if(index>=0)
                {
                    var previous=readings[index];
                    readings[index]=new(key,previous.Capacity+max,previous.Required+required,previous.Current+current);
                }
                else readings.Add(new(key,max,required,current));
            }
            // Disabled blocks can omit the live node. Preserve the type and rating in this case.
            if(primary is { } rated)
            {
                var key=ResourceName(rated.Type);
                var capacity=Rate(rated.Type,rated.Amount);
                int index=readings.FindIndex(x=>x.Resource==key);
                if(index<0)
                {
                    // Some blocks have a dedicated power sink without an IResourceNode provider.
                    float required=0,current=0;
                    if(power!.Enabled && power.Functional && Sink?.GetValue(power) is DEntityContext handle &&
                        handle.TryGet<ResourceNode>(out var node))
                    {
                        resourceKeys[rated.Type.Guid]=node.ResourceType;
                        required=Rate(rated.Type,node.MaxResourcesIn);
                        if(handle.TryGet<ResourceFlow>(out var flow)) current=Rate(rated.Type,flow.CurrentFlow);
                    }
                    readings.Add(new(key,Math.Max(required,capacity),required,current,power.Supplied));
                }
                else readings[index]=readings[index] with
                    { Capacity=Math.Max(capacity,readings[index].Capacity),Supplied=power!.Supplied };
            }
            // Converter and powerable components can report the same sink's rating twice.
            if(machines.TryGetValue(id,out var machine))
            {
                int index=readings.FindIndex(i=>i.Resource=="Electricity");
                float ratedMW=(float)machine.Definition.ConsumedResource/1000f;
                if(index>=0 && ratedMW>0)
                    readings[index]=readings[index] with { Capacity=Math.Max(readings[index].Required,ratedMW) };
            }
            if(output.HasValue) PowerOutputAccess.Current[id]=output.Value;
            else PowerOutputAccess.Current.TryRemove(id,out _);
            if(readings.Count==0) ResourceAccess.Inputs.TryRemove(id,out _);
            else if(!ResourceAccess.Inputs.TryGetValue(id,out var previousInputs) || !previousInputs.SequenceEqual(readings))
                ResourceAccess.Inputs[id]=[..readings];
            if(!FlowAccess.Blocks.TryGetValue(id,out var old) || !old.Inputs.SequenceEqual(readings) ||
               (outputs==null ? !old.Outputs.IsEmpty : !old.Outputs.SequenceEqual(outputs)))
            {
                var next=new ResourceReadings(id,ResourceAccess.Inputs.GetValueOrDefault(id,[]),outputs==null?[]:[..outputs]);
                FlowAccess.Blocks[id]=next;
                if(old!=null)ModManager.Dispatch(c=>c.Publish(new ResourceChange(old,next)));
            }
        }
        finally { buffer.Dispose(); }
    }

    private void SampleResources()
    {
        if(upgrades.Count>0)RefreshUpgrades();
        foreach(var (id,change) in demandChanges)
        {
            if(!change.Owner.IsCancellationRequested) continue;
            demandChanges.Remove(id);
            try
            {
                // Respect subsequent changes made by the game itself.
                if(powered.TryGetValue(id,out var power) && Sink?.GetValue(power) is DEntityContext handle &&
                    handle.TryGet<ResourceNode>(out var node) && node.MaxResourcesIn==change.Written)
                {
                    node.MaxResourcesIn=change.Original;
                    handle.Set(node);
                }
            }
            catch(Exception ex) { Report(ex); }
        }
        var totals=new Dictionary<(long,string),float>();
        foreach(var (id,(block,sources)) in resources)
        {
            try
            {
                SampleInputs(id,block,sources);
                if(grids.TryGetValue(block.Grid,out var grid) && ResourceAccess.Inputs.TryGetValue(id,out var inputs))
                    foreach(var input in inputs)
                    {
                        var pair=(grid.Id,input.Resource);
                        totals[pair]=totals.GetValueOrDefault(pair)+input.Required;
                    }
            }
            catch(Exception ex)
            {
                ResourceAccess.Inputs.TryRemove(id,out _);
                PowerOutputAccess.Current.TryRemove(id,out _);
                Report(ex);
            }
        }

        var present=new HashSet<(long,string)>();
        foreach(var (id,entry) in entityGrids)
        {
            try
            {
                if(entry.Grid.Entity.TryGet<ResourceDistributorComponent>() is not { } distributor) continue;
                foreach(var type in resourceTypes)
                {
                    var key=resourceKeys.GetValueOrDefault(type.Guid,type.Name.TextId);
                    if(distributor.TryGetResourceStats(key) is not { } stats) continue;
                    var name=ResourceName(type);
                    var pair=(id,name);
                    var demand=totals.GetValueOrDefault(pair);
                    if(name=="Electricity")
                        foreach(long other in ConnectionAccess.Current.Group(id,GridLinkKind.Electrical))
                            if(other!=id) demand+=totals.GetValueOrDefault((other,name));
                    ResourceAccess.Supply[pair]=new(Rate(type,stats.AvailableResources),
                        Rate(type,stats.ConsumedResources),demand);
                    present.Add(pair);
                }
            }
            catch(Exception ex) { Report(ex); }
        }
        foreach(var key in ResourceAccess.Supply.Keys)
            if(!present.Contains(key)) ResourceAccess.Supply.TryRemove(key,out _);
    }

    private async Task<bool> RequestInput(long id,long viewer,string resource,float amount,
        CancellationToken lifetime,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            upgrades.TryGetValue(id,out var active) && active.Slots.ContainsKey(UpgradeSlot.Power) ||
            !powered.TryGetValue(id,out var power) || !power.Enabled || !power.Functional || power.IsDestroyed ||
            power.Definition.ConsumedResource is not { } rated || ResourceName(rated.Type)!=resource ||
            Sink?.GetValue(power) is not DEntityContext handle || !handle.TryGet<ResourceNode>(out var node) ||
            !float.IsFinite(amount) || amount<0 || amount>Rate(rated.Type,rated.Amount)) return false;
        var requested=(FixedPoint)((decimal)amount*(rated.Type.FlowRateUnits==Unit.Kilowatts ? 1000 : 1));
        var baseline=node.MaxResourcesIn;
        if(demandChanges.TryGetValue(id,out var existing))
        {
            if(existing.Owner!=lifetime) return false;
            if(existing.Written==baseline) baseline=existing.Original;
        }
        node.MaxResourcesIn=requested;
        handle.Set(node);
        demandChanges[id]=(lifetime,baseline,requested);
        return true;
    }
}
