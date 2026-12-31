using SE2ML;

public sealed class Entry : SE2Mod
{
    protected override void OnLoad()
    {
        Api.PowerChanged += change =>
        {
            if (change.Before.Working != change.After.Working)
                Api.Trace($"Block {change.BlockId} working={change.After.Working}");
        };
        Api.RegisterCommand(Api.Id, "Report active refineries", (_, _) =>
        {
            var sample = Api.GetActivity();
            return Task.FromResult(sample == null ? "Load a world first." :
                $"Working refineries {sample.WorkingRefineries}/{sample.Refineries}");
        });
    }
}
