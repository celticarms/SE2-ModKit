using System.Collections.Immutable;
namespace SE2ML;

public sealed record ObjectiveInfo(string Id,string State,bool Critical,bool? Visible,string? ContractId,string TitleKey);
public sealed record ContractInfo(string Id,Guid? Definition,string? Name,bool Accepted,bool Finished,bool Completed,bool Failed,bool Focused)
{
    public RewardInfo? Reward {get;init;}
    public ImmutableArray<long> OfferedAt { get; init; }=[];
}
public sealed record MissionInfo(bool IsMission,bool Playing,bool Completed,bool Failed,
    ImmutableArray<ObjectiveInfo> Objectives,bool? ContractsEnabled,ImmutableArray<ContractInfo> Contracts)
{
    public ColonyProgress? Progress {get;init;}
}
public sealed record GridPermissions(bool CanMerge,bool? CanLink);
public enum OwnershipRequest { Check, Create, Cancel, Accept }

internal static class SessionQueries
{
    internal static Func<CancellationToken,Task<MissionInfo?>>? Mission;
    internal static Func<long,long,long?,CancellationToken,Task<GridPermissions?>>? Permissions;
    internal static Func<long,long,OwnershipRequest,CancellationToken,Task<bool>>? Transfer;
}

public sealed partial class ModContext
{
    private WorldSave? latestSave;
    public WorldSave? LastWorldSave => Volatile.Read(ref latestSave) is {} saved &&
        saved.World.Id==World?.Id && saved.World.StorageId==World.StorageId && !WorldStopping.IsCancellationRequested ? saved : null;

    /// <summary>Wait for the next confirmed save in this world. Does not request a save.</summary>
    public async Task<WorldSave> WaitForSaveAsync(CancellationToken token=default)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,token);
        var completion=new TaskCompletionSource<WorldSave>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Saved(WorldSave value)=>completion.TrySetResult(value);
        WorldSaved+=Saved;
        try { return await completion.Task.WaitAsync(stop.Token).ConfigureAwait(false); }
        finally { WorldSaved-=Saved; }
    }

    public async Task<MissionInfo?> ReadMissionAsync(CancellationToken token=default)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,token);
        stop.Token.ThrowIfCancellationRequested();
        return SessionQueries.Mission is {} read ? await read(stop.Token).ConfigureAwait(false) : null;
    }

    /// <summary>Permission only. Supply the first grid's mechanical block ID for a link decision.</summary>
    public async Task<GridPermissions?> ReadGridPermissionsAsync(long first,long second,long? mechanicalBlock=null,CancellationToken token=default)
    {
        if(first==second || first<=0 || second<=0 || mechanicalBlock<=0)return null;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,token);
        stop.Token.ThrowIfCancellationRequested();
        return SessionQueries.Permissions is {} read ? await read(first,second,mechanicalBlock,stop.Token).ConfigureAwait(false) : null;
    }

    /// <summary>Check or request a transfer to a player. For Accept, peer is the expected current owner. For Cancel, use zero.</summary>
    public async Task<bool> RequestOwnershipAsync(long grid,long peer,OwnershipRequest operation=OwnershipRequest.Check,CancellationToken token=default)
    {
        if(grid<=0 || !Enum.IsDefined(operation) || (operation==OwnershipRequest.Cancel ? peer!=0 : peer==0))return false;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,token);
        stop.Token.ThrowIfCancellationRequested();
        return SessionQueries.Transfer is {} send && await send(grid,peer,operation,stop.Token).ConfigureAwait(false);
    }
}
