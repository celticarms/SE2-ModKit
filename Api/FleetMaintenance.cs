namespace SE2ML;

internal sealed partial class ScriptWorld
{
    private static readonly SemaphoreSlim stockGate = new(1,1);

    private void SetDuty(long block, int seconds)
    {
        Target(block);
        var s = Assignment();
        bool serviceOnly = block == Locate(s.Port);
        if (!serviceOnly && api.GetDevice(block)?.Kind != DeviceKind.Drill)
            throw new InvalidOperationException("Choose an onboard drill or the assigned port for service only.");
        var drill = serviceOnly ? null : Address(block);
        if (s.Mission != null && drill != s.Mission.Drill) throw new InvalidOperationException("Use the assigned drill.");
        api.SaveShuttle(s with { Duty = new(drill,seconds) });
    }

    private void SetStock(long bin, long depot, Guid item, decimal target, decimal reserve)
    {
        var s = Assignment();
        Target(bin);
        if (target is <= 0 or > 1000000 || reserve is < 0 or > 1000000 ||
            api.GetInventory(new(bin,0)) == null || api.GetInventory(new(depot,0)) == null ||
            api.GetBlock(depot)?.GridId != api.GetBlock(Locate(s.Dock))?.GridId)
            throw new InvalidOperationException("Use an onboard bin and a station depot with valid stock limits.");
        api.SaveShuttle(s with { Stock = new(Address(depot),Address(bin),item,target,reserve) });
    }

    private async Task Share(MiningShuttle s, FleetStock stock, CancellationToken ct)
    {
        await stockGate.WaitAsync(ct);
        try
        {
            var port = Locate(s.Port);
            Target(port);
            var dock = Locate(s.Dock);
            if (api.GetConnectorPair(dock) is not { } pair || pair.RemoteBlock != port) return;
            if (api.GetGridOwnership(pair.LocalGrid) is not { CanBuild:true } owner ||
                owner.OwnerId != api.Session?.LocalPlayerId || owner.ViewerId != owner.OwnerId)
                throw new InvalidOperationException("Use your own station.");
            InventoryKey from = new(Locate(stock.Depot),0), to = new(Locate(stock.Bin),0);
            Target(to.BlockId);
            decimal Count(InventoryKey key) => (api.GetInventory(key) ?? throw new InvalidOperationException("Missing bin."))
                .Items.Where(i => i.Definition == stock.Item).Sum(i => i.Amount);
            var reserve = api.MiningShuttles.Where(x => x.Stock?.Depot == stock.Depot && x.Stock.Item == stock.Item)
                .Max(x => x.Stock!.Reserve);
            decimal before = Count(from), held = Count(to);
            var move = Math.Min(before-reserve,stock.Target-held);
            if (move <= 0) return;
            var receipt = await api.RouteConnectorAsync(pair,from,to,stock.Item,move,false,ct);
            if (receipt.Moved > 0)
                await WaitUntil(() => Count(from) == before-receipt.Moved && Count(to) == held+receipt.Moved,ct);
            api.Log($"Fleet depot supplied {s.Terminal.Grid} {receipt.Moved}/{move}, remaining {Count(from)}.");
        }
        finally { stockGate.Release(); }
    }

    internal async Task PerformDuty(MiningShuttle scheduled, CancellationToken ct)
    {
        var s = Assignment();
        if (s.Duty == null || s.Duty != scheduled.Duty || s.Status == "Review" || api.ReadDispatch(s.Terminal).Paused) return;
        Target(Locate(s.Pilot));
        if (api.GetGrid(grid)?.Physics is not { Speed: < .1 } || api.GetDevice(Locate(s.Pilot)) is not { Occupied:false }) return;
        if (s.Stock != null) await Share(s,s.Stock,ct);
        if ((s.Supply?.Spares ?? s.Care?.Spares) is { } spares)
            await AutoRepair(Locate(spares),16,ct);
        if (s.Mission != null && s.Mission.Drill == s.Duty.Drill)
        {
            if (s.Status == "Ready" && api.GetDevice(Locate(s.Mission.Drill))?.Working != true) return;
            await ResumeShift(ct);
        }
    }
}
