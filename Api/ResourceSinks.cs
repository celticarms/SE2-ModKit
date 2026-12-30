using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Resource rates in MW for Electricity, L/s for gases and water. Capacity is the
/// theoretical maximum. Required is the current requested input. Current is delivered flow.</summary>
public sealed record ResourceInput(string Resource,float Capacity,float Required,float Current,bool? Supplied=null)
{
    public float Ratio=>Required>0 ? Math.Clamp(Current/Required,0,1) : 1;
    public bool IsPowered=>Supplied ?? (Required<=0 || Current>=Required);
}

/// <summary>Supply and measured use from SE2's distributor. Requested is the sum of
/// tracked demand on the electrical group or, for conveyor resources, the named grid.</summary>
public sealed record ResourceSupply(float Available,float Consumed,float Requested);

internal static class ResourceAccess
{
    internal static readonly ConcurrentDictionary<long,ImmutableArray<ResourceInput>> Inputs=new();
    internal static readonly ConcurrentDictionary<(long,string),ResourceSupply> Supply=new();
    internal static readonly ConcurrentDictionary<Guid,ushort> Priorities=new();
    internal static Func<long,long,string,float,CancellationToken,CancellationToken,Task<bool>>? Request;
    internal static void Reset()
    {
        Volatile.Write(ref Request,null);
        Inputs.Clear();
        Supply.Clear();
        Priorities.Clear();
    }
}

public sealed partial class ModContext
{
    public ImmutableArray<ResourceInput> GetResourceInputs(long blockId) =>
        JobStopping.IsCancellationRequested ? [] : ResourceAccess.Inputs.GetValueOrDefault(blockId,[]);
    public ResourceSupply? GetResourceSupply(long gridId,string resource="Electricity") =>
        JobStopping.IsCancellationRequested ? null : ResourceAccess.Supply.GetValueOrDefault((gridId,resource));
    public ushort? GetResourcePriority(Guid definitionId) =>
        !JobStopping.IsCancellationRequested && ResourceAccess.Priorities.TryGetValue(definitionId,out var priority)
            ? priority : null;

    /// <summary>Change the active primary demand of a local, authorized block in the same units as
    /// GetResourceInputs. SE2 can recalculate this value when the device's state changes.</summary>
    public async Task<bool> SetResourceDemandAsync(long blockId,string resource,float amount,CancellationToken cancellationToken=default)
    {
        var lifetime=JobStopping;
        using var source=CancellationTokenSource.CreateLinkedTokenSource(lifetime,cancellationToken);
        source.Token.ThrowIfCancellationRequested();
        if(!float.IsFinite(amount) || amount<0) throw new ArgumentOutOfRangeException(nameof(amount));
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } ||
            !OwnershipAccess.CanEdit(blockId) || !GetResourceInputs(blockId).Any(i=>i.Resource==resource && i.Capacity>=amount) ||
            Volatile.Read(ref ResourceAccess.Request) is not { } request) return false;
        return await request(blockId,viewer,resource,amount,lifetime,source.Token).ConfigureAwait(false);
    }
}
