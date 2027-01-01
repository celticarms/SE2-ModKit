namespace SE2ML;

internal sealed class WorldClosingException() : OperationCanceledException("World is unloading.");

public sealed record InventoryChange(InventoryKey Inventory, Guid Item, string Name, decimal Delta);
/// <summary>Inferred from a unique recipe matching consumption and output in one inventory signal.</summary>
public sealed record ProductionCompletion(long BlockId, Guid Recipe);
public sealed record PowerChange(long BlockId, PowerState Before, PowerState After);

public sealed partial class ModContext
{
    private sealed record SessionScope(WorldInfo World, CancellationTokenSource Lifetime)
    {
        internal CancellationToken Token { get; } = Lifetime.Token;
        internal System.Collections.Concurrent.ConcurrentDictionary<long,long> Revisions { get; }=new();
        internal System.Collections.Concurrent.ConcurrentDictionary<long,StorageBinding> Entities { get; }=new();
    }

    public event Action<WorldInfo>? StorageReady;
    internal void AttachStorage(WorldInfo world)
    {
        if (session is not { } scope || scope.World.Id != world.Id) return;
        session = scope with { World = world };
        foreach(var binding in scope.Entities.Values)
            try { if(binding.Available()) binding.Store.Open(); }
            catch(Exception ex) { Log("Entity storage failed to attach: "+ex.Message); }
        NotifyEach(StorageReady, world, "Storage");
    }
    private volatile SessionScope? session;
    public WorldInfo? World => session?.World;
    public CancellationToken WorldStopping => session?.Token ?? new CancellationToken(true);

    private void BeginWorld(WorldInfo world)
    {
        EndWorld();
        session = new(world, CancellationTokenSource.CreateLinkedTokenSource(Stopping));
    }

    private void EndWorld()
    {
        var previous = session;
        lock(saveGate){ session = null; staged=null; }
        Stations.Clear();
        if (previous == null) return;
        try { previous.Lifetime.Cancel(); }
        catch (Exception ex) { Log($"World cancellation failed: {ex}"); }
        finally { InventoryReservation.Prune(); previous.Lifetime.Dispose(); }
    }

    public event Action<InventoryChange>? InventoryChanged;
    public event Action<ProductionCompletion>? ProductionCompleted;
    public event Action<PowerChange>? PowerChanged;
    internal void Publish(InventoryChange change) => NotifyEach(InventoryChanged, change, "Inventory");
    internal void Publish(ProductionCompletion change) => NotifyEach(ProductionCompleted, change, "Production");
    internal void Publish(PowerChange change) => NotifyEach(PowerChanged, change, "Power");

    private void NotifyEach<T>(Action<T>? handlers, T value, string kind)
    {
        if (handlers == null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(value); }
            catch (Exception ex) { Log($"{kind} callback failed: {ex}"); }
        }
    }

    public IDisposable Every(TimeSpan period, Func<CancellationToken, Task> work) => Schedule(period, work, true);
    public IDisposable After(TimeSpan delay, Func<CancellationToken, Task> work) => Schedule(delay, work, false);

    private IDisposable Schedule(TimeSpan delay, Func<CancellationToken, Task> work, bool repeat)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (delay < TimeSpan.FromMilliseconds(1) || delay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(delay));
        var token = WorldStopping;
        if (token.IsCancellationRequested) throw new InvalidOperationException("Schedule work from a loaded world.");
        var job = new ScheduledJob(token, Log);
        _ = Task.Run(() => job.Run(delay, work, repeat));
        return job;
    }

    private sealed class ScheduledJob(CancellationToken parent, Action<string> log) : IDisposable
    {
        private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(parent);
        public void Dispose()
        {
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { log($"Scheduled cancellation failed: {ex}"); }
        }

        internal async Task Run(TimeSpan delay, Func<CancellationToken, Task> work, bool repeat)
        {
            var token = stop.Token;
            try
            {
                do
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await work(token).ConfigureAwait(false);
                } while (repeat);
            }
            catch (WorldClosingException) { }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { log($"Scheduled job stopped: {ex}"); }
            finally { stop.Dispose(); }
        }
    }
}
