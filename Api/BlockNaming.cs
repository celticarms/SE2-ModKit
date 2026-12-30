namespace SE2ML;

public sealed record BlockNames(string Current, string Default);
public sealed record NameChange(BlockNames Before, string Applied, string Final);

public static class BlockNaming
{
    internal static Func<long,string?,string?,bool,CancellationToken,Task<NameChange>>? Access;

    public static async Task<BlockNames> NamesAsync(this Block block, CancellationToken token = default) =>
        (await Run(block, null, null, false, token).ConfigureAwait(false)).Before;

    public static Task<NameChange> RenameAsync(this Block block, string expected, string name,
        bool trial = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 64 || name.Any(char.IsControl)) throw new ArgumentException("Use up to 64 printable characters.", nameof(name));
        return Run(block, expected, name, trial, token);
    }

    private static async Task<NameChange> Run(Block block, string? expected, string? name, bool trial, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, block.Context.WorldStopping, block.Context.Stopping);
        stop.Token.ThrowIfCancellationRequested();
        if (!block.Exists) throw new InvalidOperationException("Block unavailable.");
        return await (Volatile.Read(ref Access) ?? throw new InvalidOperationException("Native naming unavailable."))
            (block.Id, expected, name, trial, stop.Token).ConfigureAwait(false);
    }
}
