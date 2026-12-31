using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

public sealed record ResourceKind(Guid Id,string Name,string RateUnit,bool RequiresConveyors);
public sealed record ResourceOutput(Guid Definition,string Resource,float Current,float Available,float Rated);
public sealed record ResourceReadings(long BlockId,ImmutableArray<ResourceInput> Inputs,ImmutableArray<ResourceOutput> Outputs)
{
    internal bool Same(ResourceReadings other)=>Inputs.SequenceEqual(other.Inputs) && Outputs.SequenceEqual(other.Outputs);
}
public sealed record ResourceChange(ResourceReadings Before,ResourceReadings After);

internal static class FlowAccess
{
    internal static readonly ConcurrentDictionary<long,ResourceReadings> Blocks=new();
    internal static ResourceKind[] Kinds=[];
}

public sealed partial class ModContext
{
    public ImmutableArray<ResourceKind> GetResourceKinds()=>
        WorldStopping.IsCancellationRequested?[]:[..Volatile.Read(ref FlowAccess.Kinds)];

    /// <summary>Latest sampled native inputs and outputs. Returns null for an untracked or removed block.</summary>
    public ResourceReadings? GetResourceReadings(long blockId)=>
        WorldStopping.IsCancellationRequested?null:FlowAccess.Blocks.GetValueOrDefault(blockId);

    public ImmutableArray<ResourceOutput> GetResourceOutputs(long blockId)=>GetResourceReadings(blockId)?.Outputs??[];

    /// <summary>Poll a single block. The first reading is the baseline. Stop on removal or world exit.</summary>
    public IDisposable WatchResources(long blockId,TimeSpan interval,Action<ResourceChange> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if(interval<TimeSpan.FromMilliseconds(200))throw new ArgumentOutOfRangeException(nameof(interval));
        var last=GetResourceReadings(blockId)??throw new ArgumentException("No live resource reading.",nameof(blockId));
        IDisposable? job=null;
        job=Every(interval,ct=>{
            if(GetResourceReadings(blockId) is not {} next)job?.Dispose();
            else if(!last.Same(next))
            {
                var previous=last;
                last=next;
                changed(new(previous,next));
            }
            return Task.CompletedTask;
        });
        return job;
    }
}
