using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

public enum UpgradeSlot { Speed, Yield, Power }

/// <summary>Per-machine multiplier. Yield changes output per batch. Power scales active demand.</summary>
public sealed record ProductionUpgrade(UpgradeSlot Slot,decimal Factor)
{
    internal void Validate()
    {
        if(Slot switch {
            UpgradeSlot.Power=>Factor is <0.1m or >=1m,
            UpgradeSlot.Speed or UpgradeSlot.Yield=>Factor is <=1m or >10m,
            _=>true
        }) throw new ArgumentOutOfRangeException(nameof(Factor));
    }
}

public sealed record InstalledUpgrade(ProductionUpgrade Module,string Owner)
{
    public long? MountId {get;init;}
    internal float OriginalSpeed {get;init;}
    internal decimal OriginalYield {get;init;}
}

internal static class UpgradeAccess
{
    internal static readonly ConcurrentDictionary<long,ImmutableArray<InstalledUpgrade>> Slots=new();
    internal static decimal Yield(long id)=>Slots.TryGetValue(id,out var slots)
        ? slots.FirstOrDefault(s=>s.Module.Slot==UpgradeSlot.Yield)?.Module.Factor??1m : 1m;
    internal static Func<long,long,UpgradeSlot,ProductionUpgrade?,string,long?,SavedUpgrade?,CancellationToken,CancellationToken,Task<bool>>? Change;
}

public sealed partial class ModContext
{
    public ImmutableArray<InstalledUpgrade> GetProductionUpgrades(long blockId)=>
        WorldStopping.IsCancellationRequested ? [] : UpgradeAccess.Slots.GetValueOrDefault(blockId,[]);

    public Task<bool> InstallUpgradeAsync(long blockId,ProductionUpgrade module,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(module);
        module.Validate();
        return ChangeUpgrade(blockId,module.Slot,module,token);
    }

    public Task<bool> RemoveUpgradeAsync(long blockId,UpgradeSlot slot,CancellationToken token=default)=>
        ChangeUpgrade(blockId,slot,null,token);

    private async Task<bool> ChangeUpgrade(long blockId,UpgradeSlot slot,ProductionUpgrade? module,CancellationToken token,long? mount=null,SavedUpgrade? saved=null)
    {
        var scope=WorldStopping;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(scope,token);
        stop.Token.ThrowIfCancellationRequested();
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } ||
            !OwnershipAccess.CanEdit(blockId) || Volatile.Read(ref UpgradeAccess.Change) is not {} change) return false;
        return await change(blockId,viewer,slot,module,Id,mount,saved,scope,stop.Token).ConfigureAwait(false);
    }
}
