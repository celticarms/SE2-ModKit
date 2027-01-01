using System.Collections.Immutable;
using System.Diagnostics;

namespace SE2ML;

public sealed record ConstructionCost(Guid Item,decimal Quantity);
public sealed record ConstructionStep(string Status,float Before,float After,ImmutableArray<ConstructionCost> Components);
internal static class ConstructionAccess
{
    internal static Func<long,InventoryKey,float,bool,long,CancellationToken,Task<ConstructionStep>>? Change;
}
public sealed record BatteryLoad(TimeSpan Elapsed,int Samples,BatteryReading First,BatteryReading Last,float PeakAbsoluteMW)
{
    public double DeliveredMWh=>(double)First.CurrentMWh-Last.CurrentMWh;
    public double AverageOutputMW=>DeliveredMWh/Elapsed.TotalHours;
}
public sealed record FaceProbe(string Face,WorldPoint Start,WorldPoint End,CollisionHit? Hit);

public sealed partial class Block
{
    /// <summary>Plan or perform native damage repair and construction. Before and After measure effective build progress.</summary>
    public Task<ConstructionStep> WeldAsync(InventoryKey supply,float fraction,bool preview=true,CancellationToken token=default)
        => BuildStep(supply,fraction,true,preview,token);
    /// <summary>Recover components without dismantling the final 5% of a block.</summary>
    public Task<ConstructionStep> GrindAsync(InventoryKey salvage,float fraction,bool preview=true,CancellationToken token=default)
        => BuildStep(salvage,fraction,false,preview,token);
    private async Task<ConstructionStep> BuildStep(InventoryKey key,float fraction,bool weld,bool preview,CancellationToken token)
    {
        if(fraction is not (>0 and <=1) || key.BlockId==Id)throw new ArgumentException("Use a separate inventory and a fraction in (0,1].");
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        active.Token.ThrowIfCancellationRequested();
        if(!Exists || context.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player} ||
            Volatile.Read(ref ConstructionAccess.Change) is not {} change)throw new InvalidOperationException("Local server required.");
        return await change(Id,key,weld?fraction:-fraction,preview,player,active.Token).ConfigureAwait(false);
    }

    /// <summary>Measure net energy on an existing battery without changing its mode or load.</summary>
    public async Task<BatteryLoad> MeasureLoadAsync(TimeSpan duration,CancellationToken token=default)
    {
        if(duration<TimeSpan.FromSeconds(1)||duration>TimeSpan.FromMinutes(30))throw new ArgumentOutOfRangeException(nameof(duration));
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        BatteryReading Read(){
            active.Token.ThrowIfCancellationRequested();
            return context.GetDevice(Id)?.Battery??throw new InvalidOperationException("No live battery reading.");
        }
        var first=Read();
        var last=first;
        float peak=Math.Abs(first.FlowMW);
        int count=1;
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed<duration){
            await Task.Delay(250,active.Token).ConfigureAwait(false);
            last=Read();
            if(last.CapacityMWh!=first.CapacityMWh)throw new InvalidOperationException("Capacity changed during load test.");
            peak=Math.Max(peak,Math.Abs(last.FlowMW));
            count++;
        }
        return new(clock.Elapsed,count,first,last,peak);
    }

    /// <summary>Cast six face-centre rays through the block envelope and retain physics hits on its grid.</summary>
    public async Task<ImmutableArray<FaceProbe>> ProbeCollisionAsync(CancellationToken token=default)
    {
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        var p=Info.Properties??throw new InvalidOperationException("Missing block bounds.");
        double[] min=[p.Min.X,p.Min.Y,p.Min.Z],max=[p.Max.X,p.Max.Y,p.Max.Z];
        var result=ImmutableArray.CreateBuilder<FaceProbe>();
        foreach(var (axis,sign,name) in new[]{(0,-1,"Left"),(0,1,"Right"),(1,-1,"Bottom"),(1,1,"Top"),(2,-1,"Front"),(2,1,"Back")}){
            active.Token.ThrowIfCancellationRequested();
            if(!Exists || context.GetGrid(Info.GridId) is not {} grid)throw new InvalidOperationException("Grid unavailable.");
            var v=new[]{(min[0]+max[0])/2,(min[1]+max[1])/2,(min[2]+max[2])/2};
            WorldPoint Point(int side){
                v[axis]=side<0?min[axis]-1.5:max[axis]+1.5;
                return grid.CellToWorld(v[0],v[1],v[2]);
            }
            var a=Point(sign);
            var b=Point(-sign);
            var hits=await context.CastRayAsync(a,b,active.Token).ConfigureAwait(false);
            result.Add(new(name,a,b,hits.FirstOrDefault(h=>h.EntityId==Id || h.EntityId==grid.EntityId)));
        }
        return result.ToImmutable();
    }
}
