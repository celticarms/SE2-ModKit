using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using static Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private bool CanWrite(long id,long player) =>
        ClientAccess.Current?.Session is { LocalOnly:true,HasServerAuthority:true } session &&
        session.LocalPlayerId==player && MayUseUnrestricted(id,player);

    private async Task<bool> WriteHud(long id,long player,bool expected,bool value,CancellationToken token)
    {
        if(closed) return false;
        var scene=Session.Scene;
        await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || !CanWrite(id,player) ||
            permissionBlocks[id].Block is not FunctionalBlockComponent block || block.ShowOnHud!=expected) return false;
        block.ShowOnHud=value;
        if(block.ShowOnHud!=value) return false;
        if(DeviceAccess.Current.TryGetValue(id,out var old))
            DeviceAccess.Current.TryUpdate(id,old with { ShowOnHud=value },old);
        return true;
    }

    private async Task<QueueSnapshot?> ManageQueue(long id,QueueRequest? request,CancellationToken token)
    {
        if(closed) return null;
        var scene=Session.Scene;
        await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || !machines.TryGetValue(id,out var machine)) return null;
        QueueSnapshot ReadQueue()
        {
            var data=machine.Entity.Data;
            var waiting=data.Get<ConversionQueueData>().ConversionQueue;
            var entries=ImmutableArray.CreateBuilder<MachineQueueEntry>(waiting.Count);
            for(int i=0;i<waiting.Count;i++) entries.Add(new(waiting[i].Recipe.Value.Guid,waiting[i].Times));
            return new(id,data.TryGet<ConversionQueueItem>(out var current)
                ? new MachineQueueEntry(current.Recipe.Value.Guid,current.Times) : null,entries.MoveToImmutable());
        }
        var before=ReadQueue();
        if(request==null) return before;
        if(!CanWrite(id,request.Player) || !request.Expected.Matches(before)) return null;
        if(request.Guard is {} guard)
        {
            if(guard.Multiplier!=UpgradeAccess.Yield(id))return null;
            var rule=guard.Rule;
            if(!entityGrids.TryGetValue(rule.GridId,out var grid) ||
                !renderBlocks.TryGetValue(id,out var block) || block.Grid!=grid.Grid ||
                !renderBlocks.TryGetValue(rule.Destination.BlockId,out var storage) || storage.Grid!=grid.Grid ||
                !CanWrite(rule.Destination.BlockId,request.Player) || machine.OutputInventory is not {} output)
                return null;
            var bin=storage.Entity.Components.OfType<InventoryComponent>()
                .FirstOrDefault(i=>i.InventoryIndex==rule.Destination.Index);
            decimal Count(InventoryComponent inv)=>inv.Items.ToArray()
                .Where(s=>s.Definition.Guid==rule.Target.Item).Sum(s=>(decimal)s.Amount);
            if(bin==null || !output.GetAllRelatedInventories().Contains(bin) ||
                !bin.GetAllRelatedInventories().Contains(output) ||
                rule.RequirePhysicalPath && PhysicalPath(rule.GridId,new(id,output.InventoryIndex),
                    rule.Destination,output,bin,token)==null ||
                Count(output)!=guard.Output || Count(bin)!=guard.Stored) return null;
        }
        if(request.Remove is int index)
        {
            machine.DequeueRecipe(index);
            var after=ReadQueue();
            if(!(before with { Waiting=before.Waiting.RemoveAt(index) }).Matches(after))
                throw new InvalidOperationException("Unexpected queue change. Read the queue before retrying.");
            return after;
        }
        if(request.Append is not {} addition) return null;
        foreach(var group in machine.Definition.RecipeDefinitions)
        foreach(var list in group.Value)
        foreach(var recipe in list.Recipes)
        {
            if(recipe.Guid!=addition.Recipe) continue;
            if(request.Guard!=null && (machine.InputInventory is not {} input ||
                recipe.Inputs.GroupBy(i=>i.Item.Guid).Any(g=>
                    (decimal)input.CountItem(g.First().Item)<g.Sum(i=>(decimal)i.Amount)*addition.Batches)))
                return null;
            if(!machine.TryEnqueueRecipe(recipe,addition.Batches)) return null;
            var after=ReadQueue();
            if(after.CountBatches(addition.Recipe)-before.CountBatches(addition.Recipe)!=addition.Batches)
                throw new InvalidOperationException("Unexpected batch count. Read the queue before retrying.");
            return after;
        }
        return null;
    }

    private Task<bool> ReserveInventory(InventoryReservation claim,long player,CancellationToken token) =>
        WithInventories(map=>{
            token.ThrowIfCancellationRequested();
            if((decimal)(Keen.VRage.Library.Mathematics.FixedPoint)claim.Remaining!=claim.Remaining ||
                !CanWrite(claim.Source.BlockId,player) || !map.TryGetValue(claim.Source,out var inv)) return false;
            foreach(var stack in inv.Items)
                if(stack.Definition.Guid==claim.Item) return claim.Acquire((decimal)inv.CountItem(stack.Definition));
            return false;
        },null,token);

    private Task<RouteResult> Route(RouteRequest request,CancellationToken token) => WithInventories(map=>RouteCore(request,token,map),request.GridId,token);

    private RouteResult RouteCore(RouteRequest request,CancellationToken token,Dictionary<InventoryKey,InventoryComponent> map)
    {
        token.ThrowIfCancellationRequested();
        if(!CanWrite(request.Source.BlockId,request.Player) || !map.TryGetValue(request.Source,out var source))
            throw new InvalidOperationException("Source unavailable.");
        ItemDefinition? item=null;
        foreach(var stack in source.Items)
            if(stack.Definition.Guid==request.Item) { item=stack.Definition; break; }
        if(request.Expected is {} expected)
        {
            var key=request.Targets.Single();
            if(!CanWrite(key.BlockId,request.Player) || !map.TryGetValue(key,out var destination))
                return new(request.Amount,request.Preview,[new(key,0,"Unavailable")]);
            if(request.RequirePath && (request.GridId is not long gridId ||
                PhysicalPath(gridId,request.Source,key,source,destination,token)==null))
                return new(request.Amount,request.Preview,[new(key,0,"NoPath")]);
            if(item==null || expected.Source!=(decimal)source.CountItem(item) ||
                expected.Destination!=(decimal)destination.CountItem(item))
                return new(request.Amount,request.Preview,[new(key,0,"Stale")]);
        }
        if(item==null || request.Amount>(decimal)source.CountItem(item) ||
            (decimal)(Keen.VRage.Library.Mathematics.FixedPoint)request.Amount!=request.Amount ||
            ClientAccess.Current?.Session.RecipeCatalog.Items.TryGetValue(request.Item,out var spec)!=true ||
            (spec==null || !spec.Divisible && decimal.Truncate(request.Amount)!=request.Amount))
            throw new ArgumentException("Unavailable or invalid source quantity.");
        if(!InventoryReservation.Allows(request,(decimal)source.CountItem(item)))
            return new(request.Amount,request.Preview,[new(request.Targets[0],0,"Reserved")]);
        var steps=ImmutableArray.CreateBuilder<RouteStep>();
        decimal left=request.Amount;
        var related=source.GetAllRelatedInventories().ToHashSet();
        foreach(var key in request.Targets)
        {
            if(left==0) break;
            if(!CanWrite(key.BlockId,request.Player) || !map.TryGetValue(key,out var target))
                steps.Add(new(key,0,"Unavailable"));
            else if(request.Dock is {} dock && !DockMatches(dock,request.Player))
                steps.Add(new(key,0,"DockChanged"));
            else if(request.RequirePath && request.Expected==null &&
                PhysicalPath(0,request.Source,key,source,target,token,request.Dock)==null)
                steps.Add(new(key,0,"NoPath"));
            else if(!related.Contains(target) || !target.GetAllRelatedInventories().Contains(source))
                steps.Add(new(key,0,"Disconnected"));
            else if(!item.CanFitInventoryFilter(target) || !source.CanPushTo(target,item) || !target.CanPullFrom(source,item))
                steps.Add(new(key,0,"Blocked"));
            else
            {
                var amount=RouteStep.Fit(left,(decimal)target.Mass.Max-(decimal)target.Mass.Current,
                    spec.MassPerUnit,spec.Divisible);
                var rounded=(decimal)(Keen.VRage.Library.Mathematics.FixedPoint)amount;
                // Never round above a capacity limit.
                if(rounded>amount) rounded=(decimal)(Keen.VRage.Library.Mathematics.FixedPoint)decimal.Floor(amount);
                if(rounded<=0) { steps.Add(new(key,0,"Full")); continue; }
                if(request.Preview) { steps.Add(new(key,0,"Connected"){ MassLimitedAmount=rounded }); continue; }
                var moved=MoveChecked(source,target,item,rounded);
                request.Claim?.Spend(moved);
                left-=moved;
                steps.Add(new(key,moved,moved==0?"Rejected":"Moved"){ MassLimitedAmount=rounded });
            }
        }
        return new(request.Amount,request.Preview,steps.ToImmutable());
    }
}
