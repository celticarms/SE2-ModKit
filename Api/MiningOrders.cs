namespace SE2ML;

/// <summary>Ore demand in kg. Progress counts actual new ore in the drill, including batch overshoot.</summary>
public sealed record MiningOrder(string Name, Guid Item, decimal TargetKg, int Priority, decimal MinedKg = 0)
{
    public decimal RemainingKg => Math.Max(0, TargetKg - MinedKg);

    internal static MiningOrder? Choose(IEnumerable<MiningOrder> jobs, IEnumerable<Guid> nearby, Func<string, decimal> reserved)
        => jobs.Where(j => j.RemainingKg > reserved(j.Name) && nearby.Contains(j.Item))
            .OrderByDescending(j => j.Priority).FirstOrDefault();
}

public sealed partial class ModContext
{
    private const string MiningKey = "MiningOrders.v1";
    private readonly Dictionary<string, decimal> claims = new(StringComparer.Ordinal);

    public MiningOrder[] MiningOrders
    {
        get { lock (JobGate) return Settings.Read(MiningKey, Array.Empty<MiningOrder>()); }
    }

    internal void SetMiningOrder(string name, Guid item, decimal kg, int priority)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || kg is < 0 or > 1000000 || priority is < 0 or > 100)
            throw new ArgumentException("Check order name, total kg and priority.");
        lock (JobGate)
        {
            var jobs = MiningOrders;
            var old = jobs.SingleOrDefault(j => j.Name == name);
            if (old != null && old.Item != item) throw new InvalidOperationException("Use a different order name for another ore.");
            if (old == null && jobs.Length >= 128)
                jobs = jobs.Where(j => j.RemainingKg > 0 || claims.ContainsKey(j.Name)).ToArray();
            if (old == null && jobs.Length >= 128) throw new InvalidOperationException("Mining board full.");
            if (old == null) Settings.Write(MiningKey, jobs.Append(new MiningOrder(name, item, kg, priority)).ToArray());
            else Settings.Write(MiningKey, jobs.Select(j => j == old ? j with { TargetKg = kg, Priority = priority } : j).ToArray());
        }
    }

    internal (MiningOrder job, decimal kg)? ClaimOre(IEnumerable<Guid> nearby, decimal batch)
    {
        lock (JobGate)
        {
            var job = MiningOrder.Choose(MiningOrders, nearby, name => claims.GetValueOrDefault(name));
            if (job == null) return null;
            decimal reserved = claims.GetValueOrDefault(job.Name);
            decimal kg = Math.Min(batch, job.RemainingKg - reserved);
            claims[job.Name] = reserved + kg;
            return (job, kg);
        }
    }

    internal void FinishOre(MiningOrder job, decimal kg, decimal gain)
    {
        lock (JobGate)
        {
            if ((claims[job.Name] -= kg) == 0) claims.Remove(job.Name);
            if (gain > 0) Settings.Write(MiningKey, MiningOrders.Select(j => j.Name == job.Name && j.Item == job.Item ?
                j with { MinedKg = j.MinedKg + gain } : j).ToArray());
        }
    }
}
