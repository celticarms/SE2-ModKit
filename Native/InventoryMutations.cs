using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.InProcess;

namespace SE2ML.Native;

// Never dereference the client's components from the server. Use the replication pair
// to distinguish the current character from other bodies with the same identity.
internal sealed record BackpackPair(long Id,WeakReference<Entity> Client)
{
    internal static BackpackPair? Current;
}

public sealed partial class BlockObserver
{
    private InventoryComponent? EditableInventory(InventoryKey key,long viewer,SessionInfo session)
    {
        if(key.BlockId>0)
            return MayUseUnrestricted(key.BlockId,viewer) && containers.TryGetValue(key.BlockId,out var parts)
                ? parts.FirstOrDefault(i=>i.InventoryIndex==key.Index) : null;

        var entity=EditableCharacter(key.BlockId,viewer,session);
        return entity?.Components.OfType<InventoryComponent>().FirstOrDefault(i=>i.InventoryIndex==key.Index);
    }

    private Entity? EditableCharacter(long bodyId,long viewer,SessionInfo session)
    {
        var local=LocalIdentity();
        if(session.Character is not { IsAlive:true } body || body.IdentityId!=viewer || body.EntityId!=bodyId ||
            !local.IsValid() || (long)local!=viewer ||
            Volatile.Read(ref BackpackPair.Current) is not { } pair || pair.Id!=bodyId ||
            !pair.Client.TryGetTarget(out var client) ||
            Session.SessionComponents.FirstOrDefault<IInProcessReplicationPairingProvider>() is not { } provider) return null;

        foreach(var entity in Session.Entities)
        {
            if(!entity.Components.OfType<CharacterLifeComponent>().Any(life=>life.IsAlive) ||
                !ReferenceEquals(provider.GetPairedObject(entity),client)) continue;
            var owner=entity.Components.OfType<OwnershipComponent>().FirstOrDefault()?.Owner ??
                Session.SessionComponents.TryGet<OwnershipSessionComponent>()?.TryGetOwnerOf(entity);
            if(owner is not { } id || !id.IsValid() || (long)id!=viewer) return null;
            return entity;
        }
        return null;
    }

    private async Task<decimal> EditInventory(InventoryEdit edit,long viewer,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return 0;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !session.RecipeCatalog.Items.TryGetValue(edit.Definition,out var item) ||
            EditableInventory(edit.Key,viewer,session) is not { } inventory ||
            inventoryReader.Resolve(edit.Definition) is not { } definition ||
            !edit.Allows(inventoryReader.Capture(inventory,edit.Key.BlockId),item) ||
            (edit.Add && !definition.CanFitInventoryFilter(inventory))) return 0;
        FixedPoint requested;
        try { requested=(FixedPoint)edit.Amount; }
        catch(OverflowException) { return 0; }
        if((decimal)requested!=edit.Amount) return 0;
        var before=(decimal)inventory.CountItem(definition);
        token.ThrowIfCancellationRequested();
        if(edit.Add && edit.InitialFill is decimal ratio)
        {
            // Preserve per-item metadata in one native add. Never add with default
            // fill and then rewrite by definition, which could alter an older bottle.
            if(definition.DefaultMetaData is not ResourceContainerItemMetaData defaults) return 0;
            var metadata=defaults.DeepClone();
            metadata.FillRatio=(FixedPoint)ratio;
            inventory.AddItemByDef(new ItemStack(definition,requested,metadata),null,false);
        }
        else if(edit.Add) inventory.AddItemByDef(definition,null,requested,false);
        else if(edit.Stack is { } stack) inventory.RemoveItemByIndex((int)stack.StackNumber-1,requested);
        else inventory.RemoveItemByDef(definition,requested);
        var after=(decimal)inventory.CountItem(definition);
        if(edit.Key.BlockId>0) CaptureInventoryContents(edit.Key.BlockId);
        var delta=edit.Add ? after-before : before-after;
        if(delta<0 || delta>edit.Amount)
            throw new InvalidOperationException($"Unexpected inventory delta {delta} for {edit.Definition}.");
        return delta;
    }
}
