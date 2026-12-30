namespace SE2ML;

/// <summary>Current readings from indexed blocks. A missing cargo sample contributes no mass.</summary>
public sealed record ActivitySnapshot(int CargoBlocks, int SampledCargoBlocks, decimal CargoMassKg,
    decimal CargoCapacityKg, int Refineries, int WorkingRefineries);

public sealed partial class ModContext
{
    /// <summary>Summarize currently loaded devices across all grids or one session grid ID.
    /// Returns null outside a world. Streamed grids can change the next sample.</summary>
    public ActivitySnapshot? GetActivity(long? gridId = null)
    {
        var token = JobStopping;
        if (World == null || token.IsCancellationRequested) return null;
        int cargo = 0, sampled = 0, refineries = 0, working = 0;
        decimal mass = 0, capacity = 0;
        foreach (var block in GetBlocks())
        {
            if (gridId.HasValue && block.GridId != gridId.Value) continue;
            if (!block.HasInventory && !block.HasProduction) continue;
            var device = GetDevice(block.Id);
            if (device?.Kind == DeviceKind.Refinery)
            {
                refineries++;
                if (device.Working) working++;
            }
            else if (device?.Kind == DeviceKind.Cargo && block.HasInventory)
            {
                cargo++;
                var inventories = GetInventories(block.Id);
                if (inventories.IsEmpty) continue;
                sampled++;
                foreach (var slot in inventories)
                {
                    mass += slot.Mass;
                    capacity += slot.MassLimit;
                }
            }
        }
        return token.IsCancellationRequested ? null :
            new(cargo, sampled, mass, capacity, refineries, working);
    }

    /// <summary>Sample on a background timer. Report the first reading after one interval,
    /// then only changes by value. Use immutable values and thread-safe callbacks.
    /// Dispose to stop early. World exit or mod shutdown cancels the timer.</summary>
    public IDisposable WatchChanges<T>(TimeSpan interval, Func<T> read, Action<T> changed)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(changed);
        bool first = true;
        T? previous = default;
        return Every(interval, token =>
        {
            var current = read();
            if (!token.IsCancellationRequested && (first || !EqualityComparer<T>.Default.Equals(previous, current)))
            {
                changed(current);
                previous = current;
                first = false;
            }
            return Task.CompletedTask;
        });
    }
}
