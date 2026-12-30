using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<bool> RenameEntity(long entityId,string expected,string name,long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=player) return false;

        // Recheck permissions and compare the live name on the server thread. A client
        // snapshot may predate a change made in the terminal or by a different mod.
        if(entityId<0)
        {
            long id=-entityId;
            if(!entityGrids.TryGetValue(id,out var entry)) return false;
            var grid=entry.Grid;
            var entity=grid.Entity;
            var viewer=LocalIdentity();
            var owner=entity.TryGet<OwnershipComponent>()?.Owner ??
                Session.SessionComponents.TryGet<OwnershipSessionComponent>()?.TryGetOwnerOf(entity) ?? default;
            if(!viewer.IsValid() || (long)viewer!=player || owner!=viewer ||
                Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(entity,viewer)!=true ||
                grid.DisplayName.ToString()!=expected) return false;
            if(expected!=name) grid.DisplayName=new LocalizableText(name);
            var applied=grid.DisplayName.ToString();
            if(EntityAccess.Grids.TryGetValue(id,out var snapshot))
                EntityAccess.Grids.TryUpdate(id,snapshot with { Name=applied },snapshot);
            return applied==name;
        }
        if(!MayUseUnrestricted(entityId,player) ||
            permissionBlocks[entityId].Block is not FunctionalBlockComponent block ||
            block.DisplayName.ToString()!=expected) return false;
        var result=ReadOrRenameBlock(block,expected,name,false);
        if(DeviceAccess.Current.TryGetValue(entityId,out var current))
            DeviceAccess.Current.TryUpdate(entityId,current with { Name=result.Final },current);
        return result.Final==name;
    }
}
