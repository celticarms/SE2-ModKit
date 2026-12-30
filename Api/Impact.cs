using System.Diagnostics;

namespace SE2ML;

public sealed record ImpactReport(int Samples,double PeakApproachSpeed,double PeakTargetSpeed,
    double ClosestCentres,float? HealthBefore,float? HealthAfter,bool TargetRemoved);
public sealed partial class Block
{
    /// <summary>Observe two moving grids without applying forces. Distances use block centres, in metres.</summary>
    public async Task<ImpactReport> ObserveImpactAsync(Block sled,TimeSpan duration,CancellationToken token=default)
    {
        if(sled.Context!=context || sled.Info.GridId==Info.GridId || duration<TimeSpan.FromSeconds(1) ||
            duration>TimeSpan.FromMinutes(1))throw new ArgumentException("Use two grids and a 1–60 second observation.");
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        var start=context.GetBlock(Id)?.Properties?.AbsoluteHealth;
        int samples=0;
        double approach=0,peak=0,min=double.PositiveInfinity;
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed<duration){
            active.Token.ThrowIfCancellationRequested();
            if(!Exists || !sled.Exists)break;
            if(context.GetEntity(Id) is not {Position:{} a,Grid.Physics:{} target} ||
               context.GetEntity(sled.Id) is not {Position:{} b,Grid.Physics:{} body})
                throw new InvalidOperationException("Missing physics sample.");
            var x=a.X-b.X;var y=a.Y-b.Y;var z=a.Z-b.Z;
            double distance=Math.Sqrt(x*x+y*y+z*z);
            min=Math.Min(min,distance);
            var v=body.LinearVelocity;var u=target.LinearVelocity;
            if(distance>.001)approach=Math.Max(approach,((v.X-u.X)*x+(v.Y-u.Y)*y+(v.Z-u.Z)*z)/distance);
            peak=Math.Max(peak,target.Speed);
            samples++;
            await Task.Delay(50,active.Token).ConfigureAwait(false);
        }
        if(samples==0)throw new InvalidOperationException("No impact samples.");
        active.Token.ThrowIfCancellationRequested();
        var end=context.GetBlock(Id);
        return new(samples,approach,peak,min,start,end?.Properties?.AbsoluteHealth,end==null);
    }
}
