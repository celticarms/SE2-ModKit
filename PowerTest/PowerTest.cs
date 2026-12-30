using SE2ML;

public sealed class PowerTest : IMod
{
    private int attempted;
    public void OnLoad(ModContext context)
    {
        context.WorldLoaded += world => {
            if (Interlocked.Exchange(ref attempted,1) != 0) return;
            var target = context.GetBlocks().SingleOrDefault(b =>
                b.DefinitionId == Guid.Parse("c9dde971-eefd-43ef-be2c-1bad908fe511") &&
                b.Properties?.Min == new GridCell(-554,6,-494) && b.GridId == 1);
            if (target == null) { context.Log("No matching test door"); return; }
            context.Log($"Selected {target}");
            _ = Test(target.Id);
        };

        async Task Test(long id)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                var initial = await context.ReadPowerAsync(id);
                context.Log($"ID {id} initial {initial}");
                if (!initial.Enabled) return;
                var cycle = await context.TestPowerCycleAsync(id);
                context.Log($"ID {id} cycle {cycle}");
                await Task.Delay(1500).ConfigureAwait(false);
                var final = await context.ReadPowerAsync(id);
                context.Log($"ID {id} final {final}");
            }
            catch (Exception ex) { context.Log($"Test failed: {ex}"); }
        }
    }
}
