using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private bool changingConstruction;

    private async Task<ConstructionStep> ChangeConstruction(long id,InventoryKey key,float delta,bool preview,
        long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading || changingConstruction ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=player || !damageTargets.TryGetValue(id,out var block) || block.IsDestroyed ||
           key.BlockId==id || !damageTargets.TryGetValue(key.BlockId,out var store) || store.Grid!=block.Grid ||
           EditableInventory(key,player,session) is not {} inv)
            throw new InvalidOperationException("Use an editable inventory on the same local grid.");
        var grid=block.Grid.Entity;
        var viewer=LocalIdentity();
        if(!viewer.IsValid() || (long)viewer!=player || grid.TryGet<OwnershipComponent>()?.Owner!=viewer ||
           Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(grid,viewer)!=true ||
           permissionBlocks.ContainsKey(id) && !MayUseUnrestricted(id,player))
            throw new InvalidOperationException("Grid ownership and build access required.");

        bool weld=delta>0;
        // Keen prices both construction and damage against effective build progress.
        float Progress() => weld ? block.EffectiveBuildProgress : block.BuildProgress;
        float before=Progress();
        var costs=ImmutableArray.CreateBuilder<ConstructionCost>();
        ConstructionStep Result(string status)=>new(status,before,Progress(),costs.ToImmutable());
        if((!weld && block.HealthIntegrity!=1) || block.Definition.Items.Any(i=>(decimal)block.CountPrepaidItem(i.Item)>0))
            return Result("DamagedOrPrepaid");
        if(!weld && before<=.05f || weld && before>=1)return Result("Limit");
        delta=(weld?Math.Min(1,before+delta):Math.Max(.05f,before+delta))-before;
        var buffer=new Buffer<ItemAmount>(Allocator.Pool,"SE2ML.Construction");
        var parts=new Dictionary<ItemDefinition,decimal>();
        try{
            block.GetItemsDelta(buffer.GetReference(),ref delta);
            foreach(var item in buffer.ReadOnlyData)
                parts[item.Item]=parts.GetValueOrDefault(item.Item)+Math.Abs((decimal)item.Amount);
        }finally{buffer.Dispose();}
        foreach(var (def,n) in parts)costs.Add(new(def.Guid,n));
        var snapshot=inventoryReader.Capture(inv,key.BlockId);
        decimal mass=0;
        int slots=0;
        foreach(var (def,n) in parts){
            if(!session.RecipeCatalog.Items.TryGetValue(def.Guid,out var spec) || spec.Container!=null ||
               !spec.Stackable || n<=0 || (decimal)(FixedPoint)n!=n)return Result("UnsupportedItem");
            if(weld){
                if((decimal)inv.CountItem(def)<n)return Result("MissingComponents");
            }else{
                if(!def.CanFitInventoryFilter(inv))return Result("Filtered");
                mass+=n*spec.MassPerUnit;
                if((decimal)inv.CountItem(def)==0)slots++;
            }
        }
        if(!weld && (mass>snapshot.MassLimit-snapshot.Mass ||
            snapshot.StackLimit is int limit && snapshot.Items.Length+slots>limit))return Result("Full");
        if(preview)return Result("Ready");
        token.ThrowIfCancellationRequested();
        changingConstruction=true;
        var prior=new Dictionary<ItemDefinition,decimal>();
        try{
            // Reserve the exact inventory delta on this simulation tick. Revert if the step cannot start.
            foreach(var (def,n) in parts){
                decimal count=(decimal)inv.CountItem(def);
                prior.Add(def,count);
                if(weld)inv.RemoveItemByDef(def,(FixedPoint)n);
                else inv.AddItemByDef(def,null,(FixedPoint)n,false);
                if((decimal)inv.CountItem(def)!=count+(weld?-n:n))return Result("InventoryRejected");
            }
            block.ChangeBuildProgress(delta);
            if(Progress()==before)return Result("Blocked");
            if(Math.Abs(Progress()-before-delta)>.00001f)throw new InvalidOperationException("Unexpected build delta. Refresh the inventory.");
            return Result(weld?"Welded":"Ground");
        }finally{
            try{
                if(Progress()==before){
                    foreach(var (def,count) in prior){
                        decimal diff=count-(decimal)inv.CountItem(def);
                        if(diff>0)inv.AddItemByDef(def,null,(FixedPoint)diff,false);
                        if(diff<0)inv.RemoveItemByDef(def,(FixedPoint)(-diff));
                        if((decimal)inv.CountItem(def)!=count)throw new InvalidOperationException("Inventory rollback incomplete.");
                    }
                }
                CaptureInventoryContents(key.BlockId);
            }finally{changingConstruction=false;}
        }
    }
}
