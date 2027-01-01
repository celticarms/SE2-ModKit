namespace SE2ML;

internal sealed partial class ScriptWorld
{
    private InventorySnapshot DrillBin(long drill)
    {
        Target(drill);
        if (api.GetDevice(drill)?.Kind != DeviceKind.Drill || api.GetInventory(new(drill, 0)) is not { } bin)
            throw new InvalidOperationException("Choose a drill with an inventory.");
        return bin;
    }

    private async Task MineCycles(long pilot, long drill, string? ore, double radius, decimal batch, int seconds,
        int passes, long receiver, long backup, CancellationToken ct, long buffer = 0)
    {
        if (batch is <= 0 or > 1000000 || !(radius is >= 2 and <= 24)) throw new ArgumentException("Check mining batch and radius.");
        Target(pilot);
        for (int pass = 0; pass < passes; pass++)
        {
            ct.ThrowIfCancellationRequested();
            var bin = DrillBin(drill);
            if (ore != null)
            {
                if (batch > bin.MassLimit) throw new InvalidOperationException("Batch exceeds drill capacity.");
                for (int wait = 0; bin.MassLimit - bin.Mass < batch; wait++)
                {
                    if (wait == 20) throw new InvalidOperationException("Drill still full. Empty it before continuing.");
                    if (wait == 0) api.Log($"Drill {drill} waiting for inventory space.");
                    await Task.Delay(500, ct);
                    bin = DrillBin(drill);
                }
                await Excavate(pilot, drill, ore, radius, batch, seconds, ct);
                continue;
            }
            foreach (long id in new[] { receiver, backup })
            {
                Target(id);
                if (api.GetDevice(id)?.Kind != DeviceKind.Refinery || api.GetMachineRecipes(id)?.InputIndex == null)
                    throw new InvalidOperationException("Check both refinery inputs before dispatch.");
            }
            if (bin.Items.Length > 0) await FeedOre(drill, receiver, backup, ct);
            await Survey(drill, radius, ct);
            if (api.ClaimOre(LiveStation.Survey.Select(s => s.Item), batch) is not { } claim) return;
            decimal Stored()
            {
                if (buffer == 0) return 0;
                Target(buffer);
                if (api.GetDevice(buffer)?.Kind != DeviceKind.Cargo || api.GetInventory(new(buffer, 0)) is not { } cargo)
                    throw new InvalidOperationException("Choose a dedicated cargo container.");
                return cargo.Items.Where(i => i.Definition == claim.job.Item).Sum(i => i.Amount);
            }
            decimal Mass() => DrillBin(drill).Items.Where(i => i.Definition == claim.job.Item).Sum(i => i.Amount * i.MassPerUnit)
                + Stored() * api.RecipeCatalog.Items[claim.job.Item].MassPerUnit;
            decimal keep = 0;
            decimal initial = 0;
            bool started = false;
            try
            {
                keep = Stored();
                initial = Mass();
                started = true;
                await Excavate(pilot, drill, claim.job.Item.ToString(), radius, claim.kg, seconds, ct, Mass);
            }
            finally
            {
                decimal gain = 0;
                try { if (started && !ct.IsCancellationRequested) gain = Mass() - initial; }
                finally { api.FinishOre(claim.job, claim.kg, gain); }
            }
            await FeedOre(drill, receiver, backup, ct);
            if (buffer != 0) await FeedOre(buffer, receiver, backup, ct, claim.job.Item, keep);
        }
    }

    private async Task FeedOre(long drill, long receiver, long backup, CancellationToken ct, Guid? buffered = null, decimal keep = 0)
    {
        var receivers = new[] { receiver, backup }.Distinct().ToArray();
        foreach (long id in receivers) Target(id);
        string reason = "No accepting input";
        int waits = 0;
        for (int step = 0; step < 80; step++)
        {
            ct.ThrowIfCancellationRequested();
            Target(drill);
            if (buffered != null && api.GetDevice(drill)?.Kind != DeviceKind.Cargo) throw new InvalidOperationException("Choose a cargo buffer.");
            var bin = buffered == null ? DrillBin(drill) : api.GetInventory(new(drill, 0)) ?? throw new InvalidOperationException("Buffer missing.");
            if (bin.Items.IsEmpty) return;
            var item = buffered ?? bin.Items.First().Definition;
            var amount = bin.Items.Where(i => i.Definition == item).Sum(i => i.Amount) - keep;
            if (amount <= 0) return;
            bool moved = false;
            foreach (long id in receivers)
            {
                Target(id);
                if (api.GetDevice(id)?.Kind != DeviceKind.Refinery || api.GetMachineRecipes(id)?.InputIndex is not int slot)
                    throw new InvalidOperationException("Choose a refinery with a native input.");
                var stock = await api.ReadGridLogisticsAsync(grid, ct);
                InventoryKey input = new(id, slot);
                var preview = await stock.TransferCoreAsync(bin.Key, input, item, amount, true, true, ct);
                decimal available = new ConveyorPlan(amount, true, preview.Steps).Allocated;
                if (available <= 0) { reason = preview.Steps.FirstOrDefault()?.Status ?? reason; continue; }
                Target(drill); Target(id);
                var sent = await stock.TransferCoreAsync(bin.Key, input, item, available, true, false, ct);
                if (sent.Moved <= 0) { reason = sent.Steps.FirstOrDefault()?.Status ?? reason; continue; }
                await WaitUntil(() => api.GetInventory(bin.Key)?.Items.Where(i => i.Definition == item).Sum(i => i.Amount) == keep + amount - sent.Moved, ct);
                api.Log($"Inventory {drill} sent {sent.Moved} of {item} to refinery {id}.");
                moved = true;
                break;
            }
            if (moved) continue;
            if (++waits > 20) break;
            if (waits == 1) api.Log($"Inventory {drill} waiting for refinery route or capacity ({reason}).");
            await Task.Delay(500, ct);
        }
        throw new InvalidOperationException($"Refinery unavailable ({reason}). Check the remaining drill contents and retry FeedOre.");
    }
}
