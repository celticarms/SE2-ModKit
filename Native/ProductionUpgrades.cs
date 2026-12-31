using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using Data=Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent.StaticItemConverterData;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private sealed class UpgradeState(Data baseline)
    {
        internal readonly Data Baseline=baseline;
        internal Data Last=baseline;
        internal readonly Dictionary<UpgradeSlot,(InstalledUpgrade Entry,CancellationToken Owner)> Slots=[];
        internal FixedPoint? Written;
        internal FixedPoint Original;
    }
    private readonly Dictionary<long,UpgradeState> upgrades=[];

    private async Task<bool> ChangeUpgrade(long id,long viewer,UpgradeSlot slot,ProductionUpgrade? module,
        string owner,CancellationToken scope,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(closed)return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        ct.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
           !machines.TryGetValue(id,out var machine) || !machine.Entity.Data.TryGet<Data>(out var current)) return false;
        var state=upgrades.GetValueOrDefault(id)??new UpgradeState(current);
        bool occupied=state.Slots.TryGetValue(slot,out var previous);
        if(occupied && previous.Owner!=scope || !occupied && module==null) return false;
        if(module!=null && slot==UpgradeSlot.Power && (demandChanges.ContainsKey(id) ||
           !powered.TryGetValue(id,out var power) || Sink?.GetValue(power) is not DEntityContext handle ||
           !handle.TryGet<ResourceNode>(out _) || (decimal)machine.Definition.ConsumedResource<=0))return false;
        if(module==null)state.Slots.Remove(slot);
        else state.Slots[slot]=(new(module,owner),scope);
        if(ApplyUpgrades(id,state))return true;
        if(occupied)state.Slots[slot]=previous;
        else state.Slots.Remove(slot);
        return false;
    }

    private bool ApplyUpgrades(long id,UpgradeState state)
    {
        if(!machines.TryGetValue(id,out var machine) || !machine.Entity.Data.TryGet<Data>(out var data))return false;
        decimal Factor(UpgradeSlot slot)=>state.Slots.TryGetValue(slot,out var installed)?installed.Entry.Module.Factor:1m;
        var next=data;
        if(data.SpeedMultiplier==state.Last.SpeedMultiplier)
            next.SpeedMultiplier=state.Baseline.SpeedMultiplier*(float)Factor(UpgradeSlot.Speed);
        if(data.EfficiencyMultiplier==state.Last.EfficiencyMultiplier)
            next.EfficiencyMultiplier=(FixedPoint)((decimal)state.Baseline.EfficiencyMultiplier*Factor(UpgradeSlot.Yield));
        if(next.SpeedMultiplier>100 || (decimal)next.EfficiencyMultiplier>100 || !machine.Entity.Data.TryWrite(next))return false;
        state.Last=next;
        ApplyDemand(id,state);
        if(state.Slots.Count==0) ForgetUpgrades(id);
        else
        {
            upgrades[id]=state;
            UpgradeAccess.Slots[id]=state.Slots.Values.Select(x=>x.Entry).ToImmutableArray();
        }
        return true;
    }

    private void ApplyDemand(long id,UpgradeState state)
    {
        if(!machines.TryGetValue(id,out var machine) || !powered.TryGetValue(id,out var power) ||
           Sink?.GetValue(power) is not DEntityContext sink || !sink.TryGet<ResourceNode>(out var node))return;
        var current=node.MaxResourcesIn;
        var requested=current;
        if(state.Written is {} written && written==current) requested=state.Original;
        if(state.Slots.TryGetValue(UpgradeSlot.Power,out var slot) && machine.Crafting &&
           requested==machine.Definition.ConsumedResource)
        {
            state.Original=requested;
            requested=(FixedPoint)((decimal)requested*slot.Entry.Module.Factor);
            state.Written=requested;
        }
        else state.Written=null;
        if(requested!=current){node.MaxResourcesIn=requested;sink.Set(node);}
    }

    private void ForgetUpgrades(long id)
    {
        upgrades.Remove(id);
        UpgradeAccess.Slots.TryRemove(id,out _);
    }

    private void RefreshUpgrades(bool closing=false)
    {
        foreach(var (id,state) in upgrades.ToArray())
        {
            try
            {
                bool changed=false;
                foreach(var (slot,entry) in state.Slots)
                    if(closing || entry.Owner.IsCancellationRequested) changed|=state.Slots.Remove(slot);
                if(changed) ApplyUpgrades(id,state);
                else ApplyDemand(id,state);
            }
            catch(Exception ex){Report(ex);}
        }
        if(closing){upgrades.Clear();UpgradeAccess.Slots.Clear();}
    }
}
