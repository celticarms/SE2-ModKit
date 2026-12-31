using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,CubeBlockComponent> damageTargets=[];
    private BlockDamage? submitted;
    private bool handlingDamage;

    private async Task<bool> ApplyDamage(BlockDamage hit,long player,bool dispatch,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())
        {
            if(!dispatch) throw new InvalidOperationException("Use ApplyBlockDamageAsync outside the server simulation thread.");
            await scene.MoveToDCS();
        }
        token.ThrowIfCancellationRequested();
        if(!scene.IsCurrentThreadDCS() || closed || Session.IsUnloading || handlingDamage ||
            !damageTargets.TryGetValue(hit.BlockId,out var block)) return false;
        bool Authorized()
        {
            if(block.IsDestroyed || ClientAccess.Current?.Session is not { LocalOnly:true, IsServer:true, IsDedicated:false } session ||
                session.LocalPlayerId!=player) return false;
            var grid=block.Grid.Entity;
            var viewer=LocalIdentity();
            return viewer.IsValid() && (long)viewer==player &&
                grid.TryGet<OwnershipComponent>()?.Owner==viewer &&
                Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(grid,viewer)==true;
        }
        if(!Authorized() || block.Grid.Entity.TryGet<GridDamageReceiverComponent>() is not { } receiver) return false;
        handlingDamage=true;
        try
        {
            var filtered=DamageAccess.Filter(hit,request=>ModManager.Dispatch(ctx=>ctx.BeforeDamage(request)));
            token.ThrowIfCancellationRequested();
            if(filtered.Amount<=0 || !Authorized()) return false;
            submitted=filtered;
            // Use the normal receiver so SE2's gameplay rules can reject the hit.
            receiver.DealDamage(block,filtered.Amount);
            return submitted==null;
        }
        finally { submitted=null; handlingDamage=false; }
    }

    private void PublishDamage(Action<ModContext> publish)
    {
        // A damage callback can observe the hit but cannot recursively deal another hit.
        bool previous=handlingDamage;
        handlingDamage=true;
        try { ModManager.Dispatch(publish); }
        finally { handlingDamage=previous; }
    }

    private void WatchDamage(CubeBlockComponent block,long id)
    {
        var entity=block.Entity;
        BlockDamage? pending=null;
        void Before(Entity _,BlockDamageInfo info)
        {
            if(closed) return;
            if(submitted is { } routed && routed.BlockId==id)
            {
                pending=routed with { Amount=info.AbsoluteDamage };
                submitted=null;
                return;
            }
            pending=new(id,info.AbsoluteDamage);
            DamageAccess.Filter(pending,request=>PublishDamage(ctx=>ctx.BeforeDamage(request)));
        }
        void After(Entity _,BlockDamageInfo info)
        {
            var hit=pending ?? new(id,info.AbsoluteDamage);
            pending=null;
            if(!closed) PublishDamage(ctx=>ctx.AfterDamage(hit));
        }
        void Destroy(Entity _)
        {
            if(closed) return;
            var hit=pending ?? new(id,0);
            PublishDamage(ctx=>ctx.Destroyed(hit));
        }
        void Detach()
        {
            damageTargets.Remove(id);
            appliedDents.Remove(id);
            try { CubeBlockComponent.OnBeforeTakingDamageSignal.Unsubscribe(entity,Before); }
            catch(Exception ex) { Report(ex); }
            try { CubeBlockComponent.OnAfterTakingDamageSignal.Unsubscribe(entity,After); }
            catch(Exception ex) { Report(ex); }
            try { CubeBlockComponent.OnDestroyedSignal.Unsubscribe(entity,Destroy); }
            catch(Exception ex) { Report(ex); }
        }
        try
        {
            CubeBlockComponent.OnBeforeTakingDamageSignal.Subscribe(entity,Before);
            CubeBlockComponent.OnAfterTakingDamageSignal.Subscribe(entity,After);
            CubeBlockComponent.OnDestroyedSignal.Subscribe(entity,Destroy);
            damageTargets[id]=block;
            listeners[id]=listeners.GetValueOrDefault(id)+(Action)Detach;
        }
        catch { Detach(); throw; }
    }
}
