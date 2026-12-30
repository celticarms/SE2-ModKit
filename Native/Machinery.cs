using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private sealed record DriveLease(long Until,CancellationToken Cancel,Func<bool> Stop,TaskCompletionSource<bool> Done);
    private readonly Dictionary<long,DriveLease> drives=[];
    private void StopDrives(bool all=false)
    {
        foreach(var (id,d) in drives.ToArray()){
            if(!all && !d.Cancel.IsCancellationRequested && Environment.TickCount64<d.Until &&
               connections.TryGetValue(id,out var c) && c.Link?.IsConnected==true)continue;
            drives.Remove(id);
            try{
                bool valid=connections.TryGetValue(id,out var e) && !e.Block.IsDestroyed && d.Stop();
                d.Done.TrySetResult(valid && !all && !d.Cancel.IsCancellationRequested && e?.Link?.IsConnected==true);
            }catch(Exception ex){d.Done.TrySetException(ex);}
        }
    }
    private bool JointOwner(long id,long player,out Endpoint e)
    {
        e=null!;
        var scene=Session.Scene;
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=player || !connections.TryGetValue(id,out e!) || e.Block.IsDestroyed ||
           e.Link?.IsConnected!=true)return false;
        var grid=e.Block.Grid.Entity;
        var viewer=LocalIdentity();
        if(!viewer.IsValid() || (long)viewer!=player || grid.TryGet<OwnershipComponent>()?.Owner!=viewer ||
           Session.SessionComponents.TryGet<PermissionsSessionComponent>()?.CanPlaceBlock(grid,viewer)!=true ||
           e.Block.Entity.TryGet<BlockPermissionsComponent>()!=null && !MayUseUnrestricted(id,player))return false;
        return true;
    }

    private async Task<bool> SetPistonForce(long id,long player,float force,CancellationToken token)
    {
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(!float.IsFinite(force) || force<=0 || !JointOwner(id,player,out var e) || drives.ContainsKey(id) ||
           e.Link is not PistonComponent {Locked:false,Velocity:0} piston)return false;
        piston.SetForce(force);
        return piston.Force==force;
    }

    private async Task<bool> SetJointLimits(long id,long player,float min,float max,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(!JointOwner(id,player,out var e) || drives.ContainsKey(id))return false;
        switch(e.Link){
            case PistonComponent p when !p.Locked && p.Velocity==0 && min>=p.DistanceMin && max<=p.DistanceMax:
                if(p.CurrentPosition<min-.01f || p.CurrentPosition>max+.01f)return false;
                p.SetLocalDistanceMin(min);
                p.SetLocalDistanceMax(max);
                p.SetLocalDistanceMin(min);
                return p.LocalDistanceMin==min && p.LocalDistanceMax==max;
            case HingeComponent h when !h.Locked && h.Velocity==0 && min>=h.MinLimit && max<=h.MaxLimit:
                float angle=h.Entity.Data.Get<HingeComponent.HingeData>().CurrentAngle;
                if(angle<min-.01f || angle>max+.01f)return false;
                h.SetLocalMinLimit(min);
                h.SetLocalMaxLimit(max);
                h.SetLocalMinLimit(min);
                h.SetEnableLocalLimits(true);
                return h.EnableLocalLimits && h.LocalMinLimit==min && h.LocalMaxLimit==max;
            default:return false;
        }
    }
    private async Task<bool> DriveJoint(long id,long player,float speed,int ms,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(!float.IsFinite(speed) || !JointOwner(id,player,out var e))return false;
        StopDrives();
        if(speed!=0 && drives.ContainsKey(id))return false;
        Action<float> set;
        Func<float> read;
        switch(e.Link){
            case HingeComponent h when !h.Locked || speed==0:set=h.SetVelocity;read=()=>h.Velocity;break;
            case PistonComponent p when !p.Locked || speed==0:set=p.SetVelocity;read=()=>p.Velocity;break;
            default:return false;
        }
        set(speed);
        if(read()!=speed){set(0);return false;}
        if(speed==0){
            if(drives.Remove(id,out var old))old.Done.TrySetResult(false);
            return true;
        }
        var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        drives[id]=new(Environment.TickCount64+ms,token,()=>{
            if(read()!=speed)return false;
            set(0);
            return read()==0;
        },done);
        var stopped=await done.Task.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return stopped;
    }
}
