using SE2ML;

public sealed class Entry : SE2Mod
{
    private int added, removed;
    protected override void OnLoad()
    {
        Api.BlockAdded += block => Interlocked.Increment(ref added);
        Api.BlockRemoved += block => Interlocked.Increment(ref removed);
        Api.RegisterCommand(Api.Id, "Count indexed block changes this world", (_, _) =>
            Task.FromResult($"Added {Volatile.Read(ref added)}, removed {Volatile.Read(ref removed)}"));
    }

    protected override void OnWorldLoaded(WorldInfo world)
    {
        added = removed = 0;
        Api.Trace($"Listening in world {world.Id}");
    }
}
