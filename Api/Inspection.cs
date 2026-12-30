namespace SE2ML;

public sealed record BlockInspection(BlockInfo Block, string GridName, bool HasPower);

public static class Inspection
{
    internal static Func<long?,Task<BlockInspection?>>? Inspect;
    public static Task<BlockInspection?> InspectAsync(this ModContext context,long? blockId = null) =>
        (Volatile.Read(ref Inspect) ?? throw new InvalidOperationException("Load a local world first."))(blockId);
    public static string[] LoadedMods(this ModContext context) => context.Host?.LoadedMods() ?? [];
}
