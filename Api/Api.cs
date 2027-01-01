namespace SE2ML;

public static class ScriptingApi
{
    public static Version Version { get; } = new(0, 36, 1);
}

public interface IMod
{
    void OnLoad(ModContext context);
    void OnUnload() { }
}

public sealed partial class ModContext(string id, Action<string> write)
{
    internal IModHost? Host { get; init; }
    private readonly CancellationTokenSource lifetime = new();
    public CancellationToken Stopping => lifetime.Token;
    internal Task<T> WhileActive<T>(Func<Task<T>> operation)
    {
        Stopping.ThrowIfCancellationRequested();
        return operation();
    }

    internal void Stop()
    {
        try { lifetime.Cancel(); }
        catch (Exception ex) { Log($"Cancellation callback failed: {ex}"); }
    }

    public async Task<ProductionState> ReadProductionAsync(long id) =>
        (await ProductionAccess.Run(id).ConfigureAwait(false)).Before;
    public async Task<ProductionState> SetProductionAsync(long id,float speed,decimal outputMultiplier) =>
        (await WhileActive(() => ProductionAccess.Run(id,speed,outputMultiplier)).ConfigureAwait(false)).Changed;
    public async Task<ProductionState> SetPowerRequestAsync(long id,decimal demand) =>
        (await WhileActive(() => ProductionAccess.Run(id,demand:demand)).ConfigureAwait(false)).Changed;
    public Task<ProductionTrial> TestProductionAsync(long id) => WhileActive(() => ProductionAccess.Run(id,trial:true));
    public Task<PowerState> ReadPowerAsync(long id) => PowerAccess.Read(id);
    public Task<PowerState> SetEnabledAsync(long id, bool enabled) => WhileActive(() => PowerAccess.Set(id,enabled));
    public Task<PowerCycle> TestPowerCycleAsync(long id) => WhileActive(() => PowerAccess.Cycle(id));

    public event Action<BlockInfo>? BlockAdded;
    public event Action<BlockInfo>? BlockRemoved;
    internal void NotifyBlock(BlockInfo block, bool added)
    {
        var callbacks = added ? BlockAdded : BlockRemoved;
        if (callbacks == null) return;
        foreach (Action<BlockInfo> handler in callbacks.GetInvocationList())
        {
            try { handler(block); }
            catch (Exception ex) { Log($"Block callback failed: {ex}"); }
        }
    }

    public event Action<WorldInfo>? WorldLoaded;
    public event Action<WorldInfo>? WorldUnloaded;
    public Task<BlockInfo[]> CaptureBlocksAsync(WorldInfo world) => Host?.CaptureBlocksAsync(world.Id, Log) ?? Task.FromResult(Array.Empty<BlockInfo>());
    public BlockInfo[] GetBlocks() => Host?.GetBlocks() ?? [];
    public BlockInfo? GetBlock(long id) => Host?.GetBlock(id);
    internal void Transition(WorldInfo world, bool loaded)
    {
        Volatile.Write(ref latestSave,null);
        if (loaded) BeginWorld(world);
        else EndWorld();
        NotifyEach(loaded ? WorldLoaded : WorldUnloaded, world, "World");
        if (loaded && world.StorageId != null) AttachStorage(world);
    }

    public string Id => id;
    public void Log(string message) => write($"[{id}] {message}");
    public event Action<string>? AssemblyAvailable;

    internal void Notify(string name)
    {
        try { AssemblyAvailable?.Invoke(name); }
        catch (Exception ex) { Log($"Callback failed: {ex}"); }
    }
}
