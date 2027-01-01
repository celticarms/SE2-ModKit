using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.Factions;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.GameSystems.Relations;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private long nextOwnership;
    private readonly Dictionary<long,(CubeBlockComponent Block,long Grid)> permissionBlocks=[];
    private readonly Dictionary<long,BlockOwnership> gridDefaults=[];
    private PermissionsConfiguration? permissionTypes;

    private IdentityId LocalIdentity()
    {
        var identities=Session.SessionComponents.TryGet<IdentitiesSessionComponent>();
        if(identities==null) return default;
        var local=identities.LocalIdentity;
        if(ClientAccess.Current?.Session.LocalPlayerId is not long id || local.IsValid() && (long)local==id)
            return local;
        return identities.GetPlayerIdentityIds().FirstOrDefault(player=>(long)player==id);
    }

    private void TrackOwner(CubeBlockComponent block,long id)
    {
        try
        {
            var gridId=grids.GetValue(block.Grid,_=>new GridKey(++nextGrid)).Id;
            if(!gridDefaults.TryGetValue(gridId,out var sample))
                sample=ReadGridOwner(block.Grid,gridId,LocalIdentity());
            if(block.Entity.TryGet<BlockPermissionsComponent>()!=null)
            {
                permissionBlocks[id]=(block,gridId);
                ReadBlockAccess(block,id,sample,LocalIdentity());
            }
            else OwnershipAccess.Blocks[id]=sample with { BlockId=id,BareBlock=true };
        }
        catch(Exception ex) { Report(ex); }
    }

    private BlockOwnership ReadGridOwner(CubeGridComponent grid,long id,IdentityId viewer)
    {
        var entity=grid.Entity;
        var owner=entity.TryGet<OwnershipComponent>()?.Owner ??
            Session.SessionComponents.TryGet<OwnershipSessionComponent>()?.TryGetOwnerOf(entity) ?? default;
        var permissions=Session.SessionComponents.TryGet<PermissionsSessionComponent>();
        bool valid=viewer.IsValid();
        long? player=valid ? (long)viewer : null;
        long identity=owner.IsValid() ? (long)owner : 0;
        var access=new GridOwnership(id,identity,player,
            valid ? permissions?.CanPlaceBlock(entity,viewer) : null,
            valid ? permissions?.CanCopy(entity,viewer) : null);
        if(OwnershipAccess.Grids.GetValueOrDefault(id)!=access) OwnershipAccess.Grids[id]=access;
        var sample=new BlockOwnership(0,id,identity,player,null,null,null);
        if(valid && owner.IsValid())
        {
            var relation=Session.SessionComponents.TryGet<RelationsSessionComponent>()?.GetRelationFromOwners(viewer,owner);
            sample=sample with {
                Hostile=relation.HasValue ? relation==RelationState.Hostile : null,
                Friendly=permissions?.IsFriendly(viewer,entity),
                SameFaction=Session.SessionComponents.TryGet<FactionsSessionComponent>()?.InSameFaction(viewer,owner)
            };
        }
        gridDefaults[id]=sample;
        return sample;
    }

    private void ReadBlockAccess(CubeBlockComponent block,long id,BlockOwnership sample,IdentityId viewer)
    {
        var setting=block.Entity.TryGet<BlockPermissionsComponent>();
        var permissions=Session.SessionComponents.TryGet<PermissionsSessionComponent>();
        var config=permissionTypes ??= Singleton<DefinitionManager>.Instance.GetConfiguration<PermissionsConfiguration>();
        var grid=block.Grid.Entity;
        bool? Can(StringId? use) => viewer.IsValid() && use.HasValue && setting!=null &&
            grid.TryGet<OwnershipComponent>()!=null ? permissions?.CanUseBlockAction(block.Entity,grid,viewer,use.Value) : null;
        var result=sample with {
            BlockId=id,
            AccessType=setting?.AccessType.String, AccessGroup=setting?.AccessGroup.String,
            Everyone=setting!=null && config!=null ? setting.AccessGroup==config.EveryoneAccess : null,
            Crew=setting!=null && config!=null ? setting.AccessGroup==config.CrewAccess : null,
            BasicUse=Can(config?.BasicUse), AdvancedUse=Can(config?.AdvancedUse),
            UnrestrictedUse=Can(config?.UnrestrictedUse)
        };
        if(OwnershipAccess.Blocks.GetValueOrDefault(id)!=result) OwnershipAccess.Blocks[id]=result;
    }

    private void ForgetOwner(CubeBlockComponent block,long id)
    {
        contractBoards.Remove(block);
        permissionBlocks.Remove(id);
        OwnershipAccess.Blocks.TryRemove(id,out _);
        if(grids.TryGetValue(block.Grid,out var key) &&
            (!entityGrids.TryGetValue(key.Id,out var grid) || grid.Count<=1))
        {
            gridDefaults.Remove(key.Id);
            OwnershipAccess.Grids.TryRemove(key.Id,out _);
        }
    }

    // Re-check on the server just before a terminal action or LCD edit. Snapshots can be half a second old.
    private bool MayUseUnrestricted(long id,long identity)
    {
        if(!permissionBlocks.TryGetValue(id,out var tracked) || permissionTypes==null) return false;
        var block=tracked.Block;
        var viewer=LocalIdentity();
        return viewer.IsValid() && (long)viewer==identity && !block.IsDestroyed &&
            block.Entity.TryGet<BlockPermissionsComponent>()!=null && block.Grid.Entity.TryGet<OwnershipComponent>()!=null &&
            Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanUseBlockAction(
                block.Entity,block.Grid.Entity,viewer,permissionTypes.UnrestrictedUse)==true;
    }

    // Some magnetic plates, timers and lights lack individual permission components. Require grid ownership.
    private bool OwnsBareMagnet(CubeBlockComponent block,long identity)
    {
        var viewer=LocalIdentity();
        return viewer.IsValid() && (long)viewer==identity && !block.IsDestroyed &&
            block.Entity.TryGet<BlockPermissionsComponent>()==null &&
            block.Grid.Entity.TryGet<OwnershipComponent>()?.Owner==viewer &&
            Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(block.Grid.Entity,viewer)==true;
    }

    private bool OwnsTimerGrid(long id,long identity)=>OwnsUnrestrictedDeviceGrid(id,identity,false);
    private bool OwnsUnrestrictedDeviceGrid(long id,long identity,bool light)
    {
        if(!powered.TryGetValue(id,out var block) || block.IsDestroyed ||
           block.Entity.TryGet<BlockPermissionsComponent>()!=null ||
           (light ? Lamp(block)==null : !block.Entity.Components.OfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar.TimerBlockServerComponent>().Any()))return false;
        var grid=block.Grid.Entity;
        var viewer=LocalIdentity();
        return viewer.IsValid() && (long)viewer==identity && grid.TryGet<OwnershipComponent>()?.Owner==viewer &&
            Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(grid,viewer)==true;
    }

    private void SampleOwners()
    {
        long now=Environment.TickCount64;
        if(now<nextOwnership) return;
        nextOwnership=now+500;
        try
        {
            var viewer=LocalIdentity();
            var factions=Session.SessionComponents.TryGet<FactionsSessionComponent>();
            var all=new Dictionary<long,FactionInfo>();
            void IncludeFaction(Faction? group)
            {
                if(group==null || all.ContainsKey((long)group.Identity)) return;
                all[(long)group.Identity]=new((long)group.Identity,group.Members.Select(m=>(long)m).ToImmutableArray());
            }
            if(factions!=null)
            {
                if(factions.GetFactionIdentities().Take(2).Count()==1) IncludeFaction(factions.DefaultFaction);
                if(Session.SessionComponents.TryGet<IdentitiesSessionComponent>() is { } people)
                    foreach(var player in people.GetPlayerIdentityIds()) IncludeFaction(factions.TryGetFactionOf(player));
            }
            ImmutableInterlocked.InterlockedExchange(ref OwnershipAccess.Factions,all.Values.ToImmutableArray());
            HashSet<long>? changed=null;
            foreach(var (gridId,entry) in entityGrids)
            {
                var prior=gridDefaults.GetValueOrDefault(gridId);
                if(ReadGridOwner(entry.Grid,gridId,viewer)!=prior) (changed??=[]).Add(gridId);
            }
            if(changed!=null)
                foreach(var (block,id) in ids)
                    if(!permissionBlocks.ContainsKey(id) && grids.TryGetValue(block.Grid,out var key) && changed.Contains(key.Id))
                        OwnershipAccess.Blocks[id]=gridDefaults[key.Id] with { BlockId=id,BareBlock=true };
            foreach(var (id,tracked) in permissionBlocks)
            {
                try { ReadBlockAccess(tracked.Block,id,gridDefaults[tracked.Grid],viewer); }
                catch(Exception e) { OwnershipAccess.Blocks.TryRemove(id,out _); Report(e); }
            }
        }
        catch(Exception ex)
        {
            // A failed permissions sample must not keep a stale grant alive.
            foreach(var id in permissionBlocks.Keys) OwnershipAccess.Blocks.TryRemove(id,out _);
            Report(ex);
        }
    }
}
