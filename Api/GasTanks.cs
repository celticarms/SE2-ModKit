namespace SE2ML;

internal static class GasTankAccess
{
    internal static Func<long,long,bool,CancellationToken,Task<bool>>? SetStockpile;
}

public sealed partial class ModContext
{
    /// <summary>Set an SE2 gas tank to charge-only, or return a stockpiling tank to automatic flow.
    /// Does not change the amount stored. A tank already discharging stays in that mode when passed false.</summary>
    public async Task<bool> SetGasTankStockpileAsync(long id,bool stockpile,CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(!BlockSystems.CanEdit(this,id) || Session?.LocalPlayerId is not long viewer ||
            GetDevice(id) is not { Kind:DeviceKind.GasTank, Stockpile:not null } ||
            Volatile.Read(ref GasTankAccess.SetStockpile) is not { } handler) return false;
        return await handler(id,viewer,stockpile,linked.Token).ConfigureAwait(false);
    }
}
