using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.PersistentRequests;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using ConvertMachine=Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<(InventoryKey,Guid),IPersistentExactRequestObservable> pulls=[];

    private void WatchRecipes(long id,ConvertMachine machine)
    {
        var entity=machine.Entity;
        bool running=machine.Crafting;
        Guid? active=running && entity.Data.TryGet<ConvertMachine.ConversionQueueItem>(out var first)?first.Recipe.Value.Guid:null;
        void Signal(bool started)
        {
            if(closed)return;
            try
            {
                if(running==started)return;
                running=started;
                if(started)active=entity.Data.TryGet<ConvertMachine.ConversionQueueItem>(out var q)?q.Recipe.Value.Guid:null;
                var change=new RecipeTransition(id,started,active);
                if(!started)active=null;
                ModManager.Dispatch(c=>c.Publish(change));
            }
            catch(Exception ex){Report(ex);}
        }
        void Start(Entity _)=>Signal(true);
        void Stop(Entity _)=>Signal(false);
        ConvertMachine.OnRecipeStartedSignal.Subscribe(entity,Start);
        ConvertMachine.OnRecipeStoppedSignal.Subscribe(entity,Stop);
        listeners[id]=listeners.GetValueOrDefault(id)+(Action)(()=>{
            ConvertMachine.OnRecipeStartedSignal.Unsubscribe(entity,Start);
            ConvertMachine.OnRecipeStoppedSignal.Unsubscribe(entity,Stop);
        });
    }

    private async Task<bool> SetCockpitOptions(long id,long viewer,CockpitOptions expected,CockpitOptions value,CancellationToken ct)
    {
        if(closed)return false;
        var scene=Session.Scene;
        await scene.MoveToDCS();
        ct.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || !CanWrite(id,viewer) ||
           !renderBlocks.TryGetValue(id,out var block) || block.Entity.TryGet<CockpitComponent>() is not {} cockpit ||
           cockpit.TargetBasedGyro!=expected.TargetBasedGyro || cockpit.StallWarningEnabled!=expected.StallWarningEnabled)return false;
        if(expected.TargetBasedGyro!=value.TargetBasedGyro)cockpit.TargetBasedGyro=value.TargetBasedGyro;
        if(expected.StallWarningEnabled!=value.StallWarningEnabled)cockpit.StallWarningEnabled=value.StallWarningEnabled;
        return cockpit.TargetBasedGyro==value.TargetBasedGyro && cockpit.StallWarningEnabled==value.StallWarningEnabled;
    }

    private async Task<bool> SetThrust(long id,long viewer,float expected,float value,CancellationToken ct)
    {
        if(closed)return false;
        var scene=Session.Scene;
        await scene.MoveToDCS();
        ct.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || ClientAccess.Current?.Session is not
           { HasServerAuthority:true,LocalOnly:true,LocalPlayerId:long player } || player!=viewer ||
           !float.IsFinite(value) || value is <0 or >1 || !renderBlocks.TryGetValue(id,out var block) ||
           !(MayUseUnrestricted(id,viewer) || OwnsBareMagnet(block,viewer)) ||
           block.Entity.TryGet<ThrusterComponent>() is not {} thruster || thruster.ThrustOverride!=expected)return false;
        thruster.ThrustOverride=value;
        return thruster.ThrustOverride==value;
    }

    private Task<ConveyorDiagnostic> Diagnose(InventoryKey source,InventoryKey destination,Guid item,long viewer,CancellationToken ct)
        => WithInventories<ConveyorDiagnostic>(map=>{
            if(!map.TryGetValue(source,out var from))return new("SourceMissing",null);
            if(!map.TryGetValue(destination,out var to))return new("DestinationMissing",null);
            if(from==to)return new("SameInventory",null);
            if(!CanWrite(source.BlockId,viewer) || !CanWrite(destination.BlockId,viewer))return new("Denied",null);
            if(inventoryReader.Resolve(item) is not {} def)return new("UnknownItem",null);
            var path=PhysicalPath(0,source,destination,from,to,ct);
            bool accepts=def.CanFitInventoryFilter(to);
            if(path==null)return new("NoPhysicalPath",null,accepts);
            bool pull=to.CanPullFrom(from,def),push=from.CanPushTo(to,def);
            return new(!accepts?"Filtered":!pull && !push?"DirectionBlocked":
                to.Mass.Current>=to.Mass.Max?"Full":!from.HasItem(def)?"NoStock":"Connected",path,accepts,pull,push);
        },null,ct);

    private void ReleasePull((InventoryKey,Guid) key)
    {
        if(pulls.Remove(key,out var handle))
            try { handle.Dispose(); } catch(Exception ex){Report(ex);}
    }

    private async Task<ItemPullResult> Pull(ItemPull request,long viewer,CancellationToken token)
    {
        var dest=request.Destination;
        var key=(dest,request.Item);
        var remaining=request.Amount;
        if(closed)throw new WorldClosingException();
        var scene=Session.Scene;
        await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS())throw new WorldClosingException();
        if(!CanWrite(dest.BlockId,viewer))return new("Denied",remaining);
        if(pulls.ContainsKey(key))return new("AlreadyRequested",remaining);
        if(pulls.Count>=64)return new("Busy",remaining);
        if(!renderBlocks.TryGetValue(dest.BlockId,out var block) ||
           block.Entity.Components.OfType<InventoryComponent>().FirstOrDefault(i=>i.InventoryIndex==dest.Index) is not {} inventory)
            return new("DestinationMissing",remaining);
        if(block.Grid.Entity.TryGet<PersistentRequestProcessorComponent>() is not {} processor)
            return new("NoProcessor",remaining);
        if(inventoryReader.Resolve(request.Item) is not {} item || !item.CanFitInventoryFilter(inventory))
            return new("Filtered",remaining);
        if(inventory.Mass.Current>=inventory.Mass.Max)return new("Full",remaining);
        if((decimal)(FixedPoint)remaining!=remaining)return new("InvalidAmount",remaining);
        var handle=processor.CreatePullExactRequest(inventory,(FixedPoint)remaining,item);
        if(handle==null)return new("Refused",remaining);
        pulls.Add(key,handle);
        var timer=Stopwatch.StartNew();
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                if(!pulls.TryGetValue(key,out var current) || current!=handle)return new("Removed",remaining);
                if(!CanWrite(dest.BlockId,viewer))return new("Denied",remaining);
                remaining=(decimal)handle.AmountRemaining;
                var state=handle.State.ToString();
                if(handle.IsFinished || remaining==0)return new(remaining==0?"Fulfilled":"Stopped",remaining,state);
                if(timer.Elapsed>=request.Timeout)return new("Timeout",remaining,state);
                await Task.Delay(100).ConfigureAwait(false);
                if(closed)throw new WorldClosingException();
                await scene.MoveToDCS();
                if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS())throw new WorldClosingException();
            }
        }
        finally
        {
            if(!closed && scene.IsCurrentThreadDCS() && pulls.GetValueOrDefault(key)==handle)ReleasePull(key);
        }
    }
}
