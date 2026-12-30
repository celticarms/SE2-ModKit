using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Sound;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Items.ResourceContainers;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Units;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static void ReadBatteryDefaults(Dictionary<Guid,BlockSpecialization> specs)
    {
        var definitions=Singleton<DefinitionManager>.Instance;
        var config=definitions.GetConfiguration<ResourceContainerItemsConfiguration>();
        var ratios=new Dictionary<Guid,float?>();
        foreach(var prefab in definitions.GetDefinitionsOfTypeAndDescendants<PrefabDefinition>())
        {
            var parts=prefab.Composition?.Definitions;
            if(parts==null || parts.Value.IsDefaultOrEmpty) continue;
            if(parts.Value.OfType<CubeBlockDefinition>().FirstOrDefault() is not { } block ||
                specs.GetValueOrDefault(block.Guid) is not BatterySpec cell ||
                !parts.Value.OfType<ResourceContainerInventoryDefinition>().Any(d=>d.Guid==cell.ComponentId)) continue;
            decimal total=0,stored=0;
            bool missing=false;
            foreach(var inventory in prefab.Get().ObjectBuilders.OfType<InventoryObjectBuilder>())
            {
                if(inventory.Items==null) continue;
                foreach(var stack in inventory.Items)
                {
                    if(stack.Definition==null || !config.Containers.TryGetValue(stack.Definition,out var item) ||
                        item.Resource is not { StorageUnits:Unit.KilowattHours,FlowRateUnits:Unit.Kilowatts }) continue;
                    var metadata=stack.MetaData ?? stack.Definition.DefaultMetaData;
                    if(metadata is not ResourceContainerItemMetaData data || (decimal)data.FillRatio is <0 or >1)
                    {
                        missing=true;
                        continue;
                    }
                    var capacity=(decimal)stack.Amount*(decimal)item.MaxStored;
                    total+=capacity;
                    stored+=capacity*(decimal)data.FillRatio;
                }
            }
            float? ratio=total>0 && !missing ? (float)(stored/total) : null;
            if(!ratios.TryAdd(block.Guid,ratio) && ratios[block.Guid]!=ratio) ratios[block.Guid]=null;
        }
        foreach(var (id,ratio) in ratios)
            if(ratio!=null) specs[id]=((BatterySpec)specs[id]) with { InitialStoredPowerRatio=ratio };
    }

    private readonly Dictionary<long,Action> timerSubscriptions=[];
    private void ForgetTimer(long id)
    {
        if(timerSubscriptions.Remove(id,out var close))
            try { close(); } catch(Exception ex) { Report(ex); }
    }
    private void TrackTimer(long id,TimerBlockServerComponent timer)
    {
        var entity=timer.Entity;
        void Activated(Entity sender,bool restarted)
        {
            if(closed || sender!=entity || !timerSubscriptions.ContainsKey(id) ||
                !instruments.TryGetValue(id,out var read)) return;
            try { DeviceAccess.Current[id]=read(); } catch(Exception ex) { Report(ex); }
            var activation=new TimerActivation(id,restarted);
            ModManager.Dispatch(context=>context.Publish(activation));
        }
        ForgetTimer(id);
        try
        {
            TimerBlockServerComponent.OnActivatedSignal.Subscribe(entity,Activated);
            timerSubscriptions[id]=()=>TimerBlockServerComponent.OnActivatedSignal.Unsubscribe(entity,Activated);
        }
        catch(Exception ex) { Report(ex); }
    }

    private void OpenPowerTimers()=>Volatile.Write(ref PowerTimerAccess.Apply,ConfigurePowerTimer);
    private void ClosePowerTimers()
    {
        if(PowerTimerAccess.Apply?.Target==this) Volatile.Write(ref PowerTimerAccess.Apply,null);
        foreach(var id in timerSubscriptions.Keys.ToArray()) ForgetTimer(id);
    }

    private static bool IsElectric(ResourceContainerComponent cell)=>
        cell.ResourceType.StorageUnits==Unit.KilowattHours && cell.ResourceType.FlowRateUnits==Unit.Kilowatts;

    private static BatteryReading SampleBattery(ResourceContainerComponent cell) =>
        new((float)cell.CurrentChargeValue/3600000f,(float)cell.MaxChargeValue/3600000f,(float)cell.CurrentChargeFlowRate/1000f)
        {
            ChargeMode=cell.Mode switch
            {
                ContainerMode.Auto=>BatteryChargeMode.Auto,
                ContainerMode.Charge=>BatteryChargeMode.Recharge,
                ContainerMode.Discharge=>BatteryChargeMode.Discharge,
                _=>null
            }
        };

    private static TimerReading SampleTimer(TimerBlockServerComponent timer,SilentModeComponent? sound)
    {
        var state=timer.Mode switch
        {
            TimerBlockServerComponent.TimerModeEnum.Stopped=>TimerState.Stopped,
            TimerBlockServerComponent.TimerModeEnum.Paused=>TimerState.Paused,
            TimerBlockServerComponent.TimerModeEnum.Running=>TimerState.Running,
            _=>throw new NotSupportedException("Unknown native timer state.")
        };
        double? left=timer.Data.TryGet(out TimerBlockServerComponent.TimerData data) && double.IsFinite(data.TimeLeft)
            ? Math.Max(0,data.TimeLeft) : null;
        return new(state,sound?.Silent,left);
    }

    private async Task<bool> ConfigurePowerTimer(long id,long viewer,PowerTimerEdit edit,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || (!MayUseUnrestricted(id,viewer) && !(edit.Mode==null && OwnsTimerGrid(id,viewer))) ||
            !powered.TryGetValue(id,out var poweredBlock) || !instruments.TryGetValue(id,out var read)) return false;

        var entity=poweredBlock.Entity;
        // Components can have custom tags. Never choose a write target arbitrarily.
        if(edit.Mode is { } mode)
        {
            if(read().Kind!=DeviceKind.Battery || entity.Components.OfType<ResourceContainerComponent>()
                .Where(IsElectric).Take(2).ToArray() is not [var cell]) return false;
            var selected=mode switch
            {
                BatteryChargeMode.Auto=>ContainerMode.Auto,
                BatteryChargeMode.Recharge=>ContainerMode.Charge,
                BatteryChargeMode.Discharge=>ContainerMode.Discharge,
                _=>throw new ArgumentOutOfRangeException(nameof(edit))
            };
            if(cell.Mode!=selected) cell.Mode=selected;
        }
        else
        {
            if(read().Kind!=DeviceKind.Timer || entity.Components.OfType<TimerBlockServerComponent>()
                .Take(2).ToArray() is not [var timer]) return false;
            if(edit.Delay is { } delay)
            {
                if(session.Specializations.GetValueOrDefault(poweredBlock.Definition.Guid) is not TimerSpec spec ||
                    !PowerTimerAccess.Allowed(spec,delay)) return false;
                if(timer.Duration!=delay) timer.Duration=delay;
            }
            else if(edit.Silent is bool silent && entity.Components.OfType<SilentModeComponent>()
                .Take(2).ToArray() is [var audio])
            {
                if(audio.Silent!=silent) audio.Silent=silent;
            }
            else return false;
        }
        if(closed || !instruments.TryGetValue(id,out var current) || current!=read) return false;
        var actual=read();
        DeviceAccess.Current[id]=actual;
        return edit switch
        {
            { Mode:BatteryChargeMode wanted }=>actual.Battery?.ChargeMode==wanted,
            { Delay:TimeSpan configured }=>actual.TriggerSeconds==(float)configured.TotalSeconds,
            { Silent:bool muted }=>actual.Timer?.Silent==muted,
            _=>false
        };
    }
}
