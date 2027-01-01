using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.Encounters;
using Keen.Game2.Simulation.GameSystems.Colonization;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Missions;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<CubeBlockComponent,long> contractBoards=new();

    private bool CanQuery(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return !closed && !Session.IsUnloading && Session.Scene.IsCurrentThreadDCS() &&
            ClientAccess.Current?.Session is {LocalOnly:true,IsServer:true,IsDedicated:false};
    }

    private async Task<MissionInfo?> ReadMission(CancellationToken token)
    {
        if(closed)return null;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        if(!CanQuery(token))return null;
        var mission=Session.SessionComponents.TryGet<MissionSessionComponent>();
        var contracts=Session.SessionComponents.TryGet<ContractSessionComponent>();
        if(mission==null && contracts==null)return null;
        var viewer=LocalIdentity();
        var state=viewer.IsValid()?contracts?.GetContractsStateFor(viewer):null;
        var list=ImmutableArray.CreateBuilder<ContractInfo>();
        if(contracts!=null && state!=null)
        {
            var accepted=state.AcceptedContracts.ToHashSet();
            var completed=state.CompletedContracts.ToHashSet();
            var finished=state.FinishedContracts.ToHashSet();
            var focused=state.FocusedContracts.ToHashSet();
            var failed=state.FailedContracts.Select(f=>f.Contract).ToHashSet();
            var offers=new Dictionary<ContractId,List<long>>();
            foreach(var (block,id) in contractBoards)
            {
                if(block.IsDestroyed || block.Entity.TryGet<ContractBlockComponent>() is not {} board)continue;
                foreach(var offer in contracts.GetContractsForPlayer(board.Id,viewer))
                {
                    if(!offers.TryGetValue(offer,out var boards))offers[offer]=boards=[];
                    boards.Add(id);
                }
            }
            foreach(var id in accepted.Concat(completed).Concat(finished).Concat(focused).Concat(failed).Concat(offers.Keys).Distinct())
            {
                var definition=contracts.TryGetContractData(id)?.Definition;
                RewardInfo? reward=null;
                if(definition!=null)
                {
                    var payout=contracts.GetContractReward(id,viewer);
                    reward=new((decimal)definition.CreditsReward,
                        definition.ItemRewards.IsDefaultOrEmpty?[]:[..definition.ItemRewards.Select(x=>new RewardItem(x.Definition.Guid,(decimal)x.Amount))],
                        payout.Blocks.IsDefaultOrEmpty?[]:[..payout.Blocks.Select(b=>b.Guid)],payout.Stage?.Guid,definition.UpgradeColonization);
                }
                list.Add(new(id.ToString(),definition?.Guid,definition?.DebugName,accepted.Contains(id),
                    finished.Contains(id),completed.Contains(id),failed.Contains(id),focused.Contains(id)){ Reward=reward, OfferedAt=offers.TryGetValue(id,out var boards)?[..boards.Order()]:[] });
            }
        }
        var progress=viewer.IsValid()?Session.SessionComponents.TryGet<ColonizationProgressSessionComponent>()?.GetProgressFor(viewer):null;
        return new(mission?.IsMission==true,mission?.IsPlaying==true,mission?.IsCompleted==true,mission?.IsFailed==true,
            mission?.Objectives.Select(o=>new ObjectiveInfo(o.Id,o.State.ToString(),o.IsCritical,o.IsVisible,
                o.Contract.Equals(default(ContractId))?null:o.Contract.ToString(),o.Title.ToString())).ToImmutableArray()??[],
            contracts?.Enabled,list.ToImmutable()){
                Progress=progress==null?null:new(progress.SystemColonizationProgress,[..progress.Sectors.Select(s=>
                    new SectorProgress(s.SectorId,s.State.ToString(),s.ProgressValue,s.ProgressMax,s.Stage?.Guid)).OrderBy(s=>s.Id)])
            };
    }

    private async Task<GridPermissions?> ReadPermissions(long first,long second,long? block,CancellationToken token)
    {
        if(closed)return null;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        if(!CanQuery(token) || !entityGrids.TryGetValue(first,out var a) || !entityGrids.TryGetValue(second,out var b) ||
           a.Grid.GridClosing || b.Grid.GridClosing ||
           Session.SessionComponents.TryGet<PermissionsSessionComponent>() is not {} permissions)return null;
        bool? link=null;
        if(block is long id && connections.TryGetValue(id,out var source) && source.Block.Grid==a.Grid &&
           !source.Block.IsDestroyed && source.Link is {} joint && !joint.ConnectionGroups.IsDefaultOrEmpty)
            link=permissions.CanLinkGrids(a.Grid.Entity,b.Grid.Entity,joint.ConnectionGroups);
        return new(permissions.CanMergeGrids(a.Grid.Entity,b.Grid.Entity),link);
    }

    private async Task<bool> RequestTransfer(long grid,long peer,OwnershipRequest operation,CancellationToken token)
    {
        if(closed)return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        if(!CanQuery(token) || !entityGrids.TryGetValue(grid,out var target) || target.Grid.GridClosing ||
            Session.SessionComponents.TryGet<OwnershipSessionComponent>() is not {} service)return false;
        var viewer=LocalIdentity();
        var entity=target.Grid.Entity;
        var owner=service.TryGetOwnerOf(entity);
        if(!viewer.IsValid() || ClientAccess.Current?.Session.LocalPlayerId!=(long)viewer || !owner.IsValid())return false;
        if(operation==OwnershipRequest.Accept)
            return owner!=viewer && (long)owner==peer && await service.RequestAcceptOwnershipTransfer(viewer,entity);
        if(owner!=viewer)return false;
        if(operation==OwnershipRequest.Cancel)return await service.RequestCancelOwnershipTransfer(viewer,entity);
        var other=Session.SessionComponents.TryGet<IdentitiesSessionComponent>()?.GetPlayerIdentityIds()
            .FirstOrDefault(x=>(long)x==peer)??default;
        if(!other.IsValid() || other==viewer || !service.CanCreateTransferRequest(viewer,other,entity))return false;
        return operation==OwnershipRequest.Check || operation==OwnershipRequest.Create &&
            await service.RequestCreateOwnershipTransfer(viewer,other,entity);
    }
}
