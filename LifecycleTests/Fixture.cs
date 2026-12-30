namespace Keen.Game2.Simulation.WorldObjects.CubeBlocks;

internal class CubeBlockComponent(object grid, Guid guid, bool registered)
{
    public object Grid { get; } = grid;
    public Definition Definition { get; } = new(guid);
    public bool _isBlockRegisteredInsideGrid = registered;
}
internal sealed class Definition(Guid id)
{
    public Guid Guid { get; } = id;
}
internal sealed class FunctionalBlockComponent(object grid, Guid guid) : CubeBlockComponent(grid,guid,true);
