using System.Diagnostics;

namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Submit one client-side translator sample. Refresh every frame. Requests expire after 250 ms.</summary>
    public bool TrySetToolTravel(long blockId,Guid animation,float travel) =>
        TrySetToolPose(blockId,animation,travel,0);

    public bool TrySetToolPose(long blockId,Guid animation,float travel,float degrees)
    {
        if(!float.IsFinite(degrees) || animation==Guid.Empty || travel is not (>=0 and <=5) || EmitterTarget(blockId) is not {} target)return false;
        lock(target){
            long now=Environment.TickCount64;
            var token=JobStopping;
            if(token.IsCancellationRequested || target.Tool is {} old && old.Lifetime!=token &&
                !old.Lifetime.IsCancellationRequested && now-old.Stamp<250)return false;
            target.Tool=new(animation,travel,token,now,degrees);
            return true;
        }
    }

    public float? GetAppliedToolRotation(long blockId,Guid animation)=>
        EmitterTarget(blockId)?.AppliedTool is {} applied && applied.Animation==animation &&
        applied.Lifetime==JobStopping && Environment.TickCount64-applied.Stamp<=250?applied.Degrees:null;

    public float? GetAppliedToolTravel(long blockId,Guid animation)=>
        EmitterTarget(blockId)?.AppliedTool is {} applied && applied.Animation==animation &&
        applied.Lifetime==JobStopping && Environment.TickCount64-applied.Stamp<=250?applied.Travel:null;

    /// <summary>Run a timeline on client frames. Disposing the subscription stops playback.</summary>
    public IDisposable PlayTimeline(AnimationTimeline timeline,Action<AnimationKey> apply,bool loop=true)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(apply);
        var clock=Stopwatch.StartNew();
        IDisposable? subscription=null;
        subscription=OnClientFrame(_=>{
            double now=clock.Elapsed.TotalSeconds;
            if(!loop && now>=timeline.Duration)subscription?.Dispose();
            apply(timeline.Sample(now,loop));
        });
        return subscription;
    }

    /// <summary>Animate local Z on an eligible visual leaf, one write at a time. Restore the base pose on stop.</summary>
    public async Task<bool> AnimateSubpartAsync(long blockId,long childId,AnimationTimeline timeline,
        bool loop=false,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        using var active=CancellationTokenSource.CreateLinkedTokenSource(token,JobStopping);
        var ct=active.Token;
        var child=GetBlockSubparts(blockId).SelectMany(Leaves).FirstOrDefault(x=>x.Id==childId);
        if(child==null)return false;
        var pose=child.LocalMatrix;
        var clock=Stopwatch.StartNew();
        bool moved=false,restored=false;
        try{
            while(true){
                ct.ThrowIfCancellationRequested();
                double t=clock.Elapsed.TotalSeconds;
                var z=timeline.Sample(t,loop).Travel;
                var next=pose with {M41=pose.M41+pose.M31*z,M42=pose.M42+pose.M32*z,M43=pose.M43+pose.M33*z};
                if(!await SetSubpartMatrixAsync(blockId,childId,next,ct).ConfigureAwait(false))return false;
                moved=true;
                if(!loop && t>=timeline.Duration)break;
                await Task.Delay(16,ct).ConfigureAwait(false);
            }
        }finally{
            if(moved && !JobStopping.IsCancellationRequested)
                restored=await SetSubpartMatrixAsync(blockId,childId,pose,JobStopping).ConfigureAwait(false);
        }
        return restored;
        static IEnumerable<ModelSubpart> Leaves(ModelSubpart part){
            if(part.Children.IsDefaultOrEmpty)yield return part;
            else foreach(var child in part.Children.SelectMany(Leaves))yield return child;
        }
    }
}
