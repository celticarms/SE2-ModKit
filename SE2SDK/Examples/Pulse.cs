using SE2ML;

// Set a breakpoint in Sample, then attach the managed debugger to the PID logged by the kit.
public sealed class Entry : SE2Mod
{
    private const string Revision = "pulse-v1";

    protected override void OnLoad()
    {
        Api.Trace($"Loaded {Revision} {Api.DebugInfo}");
        Api.RegisterCommand(Api.Id,"Show the current mod revision and debugger state",
            (_, _) => Task.FromResult($"{Revision} {Api.DebugInfo}"));
    }

    protected override void OnWorldLoaded(WorldInfo world)
    {
        Api.Every(TimeSpan.FromSeconds(3), Sample);
    }

    private Task Sample(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var activity = Api.GetActivity();
        Api.Trace($"{Revision} world={Api.World?.Id} cargo={activity?.CargoBlocks} attached={Api.DebugInfo.Attached}");
        return Task.CompletedTask;
    }

    protected override void OnUnload() => Api.Trace($"Stopped {Revision}");
}
