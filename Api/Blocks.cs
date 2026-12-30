namespace SE2ML;

public readonly record struct GridCell(int X, int Y, int Z);
public sealed record BlockProperties(string Name, GridCell Min, GridCell Max,
    float BuildProgress, float HealthIntegrity, float AbsoluteHealth);
public sealed record BlockInfo(long Id, long GridId, Guid DefinitionId, string ComponentType)
{
    public string? GridName { get; init; }
    public bool HasPower { get; init; }
    public bool HasInventory { get; init; }
    public int LcdSurfaces { get; init; }
    public bool HasProduction { get; init; }
    public BlockProperties? Properties { get; init; }
}
public sealed record WorldInfo(long Id)
{
    public string? StorageId { get; init; }
}
