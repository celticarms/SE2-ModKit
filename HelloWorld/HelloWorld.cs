using SE2ML;

public sealed class HelloWorld : IMod
{
    public void OnLoad(ModContext context)
    {
        context.RegisterCommand("hello", "Show the current block count", (args, token) =>
            Task.FromResult($"Hello from {context.Id}! Indexed blocks: {context.GetBlocks().Length}"));
        int changes = 0;
        void Changed(BlockInfo block, bool added)
        {
            if (++changes <= 100)
                context.Log($"Block {(added ? "added" : "removed")} present={context.GetBlock(block.Id) != null} {block}");
        }
        context.BlockAdded += block => Changed(block,true);
        context.BlockRemoved += block => Changed(block,false);
        context.WorldLoaded += world => {
            changes = 0;
            context.Log($"World {world.Id} loaded");
            _ = Inspect(world);
        };
        async Task Inspect(WorldInfo world)
        {
            try
            {
                var blocks = await context.CaptureBlocksAsync(world);
                foreach (var block in blocks.DistinctBy(b => b.ComponentType).Take(8))
                    context.Log($"Lookup {block.Id}: {context.GetBlock(block.Id)}");
            }
            catch (Exception ex) { context.Log($"Capture failed: {ex}"); }
        }
        context.WorldUnloaded += world =>
            context.Log($"World {world.Id} unloaded with {context.GetBlocks().Length} blocks");
        context.Log("Hello from SE2ML!");
        context.AssemblyAvailable += name => context.Log($"Assembly available: {name}");
    }
}
