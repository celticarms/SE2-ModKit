using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private bool servicing;
    private async Task<ModuleResult> ServiceModule(ModuleEdit edit,long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        var key=new InventoryKey(edit.Id,edit.Slot);
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || servicing ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=player || !damageTargets.TryGetValue(edit.Id,out var block) || block.IsDestroyed ||
           !damageTargets.TryGetValue(edit.Cargo.BlockId,out var store) || store.IsDestroyed || block.Grid!=store.Grid ||
           EditableInventory(key,player,session) is not {} slot || EditableInventory(edit.Cargo,player,session) is not {} cargo ||
           !slot.Entity.Components.OfType<ResourceContainerInventoryComponent>().Any(IsElectric))
            return new("Denied",null,null);
        var grid=block.Grid.Entity;
        var viewer=LocalIdentity();
        if(!viewer.IsValid() || (long)viewer!=player || grid.TryGet<OwnershipComponent>()?.Owner!=viewer ||
           Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(grid,viewer)!=true)
            return new("Denied",null,null);
        var held=inventoryReader.Capture(slot,edit.Id);
        var bin=inventoryReader.Capture(cargo,edit.Cargo.BlockId);
        bool unload=edit.Action!=ModuleAction.Install;
        if(held.Items.Length!=(unload?1:0))return new("SlotChanged",null,null);
        var old=held.Items.FirstOrDefault();
        if(old!=null && (old.Amount!=1 || old.ContainerFillRatio==null ||
           !slot.Items[0].Definition.CanFitInventoryFilter(cargo) || bin.Mass+old.MassPerUnit>bin.MassLimit ||
           bin.StackLimit is int max && bin.Items.Length>=max))return new("NoStorage",null,null);
        var spare=edit.Spare;
        if(spare!=null && (!bin.Items.Contains(spare) || spare.StackNumber==0 || spare.StackNumber>bin.Items.Length ||
           !cargo.Items[(int)spare.StackNumber-1].Definition.CanFitInventoryFilter(slot) ||
           !slot.StaticWhitelistedItems.Contains(cargo.Items[(int)spare.StackNumber-1].Definition)))
            return new("InvalidSpare",null,null);
        if(edit.Preview)return new("Ready",old?.ContainerFillRatio,spare?.ContainerFillRatio);
        servicing=true;
        try{
            if(unload && (decimal)slot.TransferByIdx(cargo,0,null,null,false)!=1)return new("UnloadRejected",null,null);
            if(spare!=null){
                bool installed=false;
                try{
                    var items=inventoryReader.Capture(cargo,edit.Cargo.BlockId).Items;
                    if(items.Contains(spare))installed=(decimal)cargo.TransferByIdx(slot,(int)spare.StackNumber-1,null,null,false)==1;
                }finally{
                    if(unload && !installed && slot.Items.IsEmpty){
                        var items=inventoryReader.Capture(cargo,edit.Cargo.BlockId).Items;
                        int index=Array.FindLastIndex(items.ToArray(),i=>i.Definition==old!.Definition && i.ContainerFillRatio==old.ContainerFillRatio && i.Amount==1);
                        if(index<0 || (decimal)cargo.TransferByIdx(slot,index,null,null,false)!=1)
                            throw new InvalidOperationException("Module remains in cargo. Refresh inventories.");
                    }
                }
                if(!installed)return new("InstallRejected",null,null);
            }
            return new("Applied",old?.ContainerFillRatio,spare?.ContainerFillRatio);
        }finally{
            servicing=false;
            CaptureInventoryContents(edit.Id);
            CaptureInventoryContents(edit.Cargo.BlockId);
        }
    }
}
