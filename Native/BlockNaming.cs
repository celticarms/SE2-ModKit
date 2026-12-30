using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Library.Localization;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<NameChange> NameBlock(long id, string? expected, string? name, bool trial, CancellationToken token)
    {
        if (closed) throw new InvalidOperationException("Session closed.");
        var scene = Session.Scene;
        await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if (closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading ||
            ids.FirstOrDefault(pair => pair.Value == id).Key is not FunctionalBlockComponent block || block.IsDestroyed)
            throw new InvalidOperationException("No functional block at this ID.");

        return ReadOrRenameBlock(block,expected,name,trial);
    }

    private static NameChange ReadOrRenameBlock(FunctionalBlockComponent block,string? expected,string? name,bool trial)
    {
        var original = block.DisplayName;
        var standard = block.Definition.LocalizableBlockTypeDisplayName;
        var before = new BlockNames(original.ToString(), standard.ToString());
        if (name == null) return new(before, before.Current, before.Current);
        if (expected != before.Current) throw new InvalidOperationException("Name changed. Read it again.");
        string applied;
        try
        {
            block.DisplayName = name == before.Default ? standard : new LocalizableText(name);
            applied = block.DisplayName.ToString();
            if (applied != name) throw new InvalidOperationException("Rename readback failed.");
        }
        finally
        {
            if (trial) block.DisplayName = original;
        }
        if (trial && !original.Equals(block.DisplayName)) throw new InvalidOperationException("Name restoration failed.");
        return new(before, applied, block.DisplayName.ToString());
    }
}
