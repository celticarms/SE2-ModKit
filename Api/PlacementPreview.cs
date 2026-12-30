namespace SE2ML;

/// <summary>One client sample enriched with cached labels. Either label can be unavailable.</summary>
public readonly record struct PlacementPreview(PlacementState State, string? BlockName,
    string? GridName, BuilderAlignment? Face, bool Visible);

public static class PlacementExtensions
{
    // The native placer can retain its last grid and report an empty face after losing a hit.
    internal static CubeBuilderInfo WithValidTarget(this CubeBuilderInfo tool)
    {
        if (tool.Active && tool.GridId.HasValue && tool.Alignment is { } face && face.Normal != default)
            return tool;
        return tool.GridId == null && tool.Alignment == null ? tool :
            tool with { GridId = null, Alignment = null };
    }

    /// <summary>Resolve names on demand without a raycast or block scan.
    /// Null means the client has no builder sample. Idle tools still return a sample.</summary>
    public static PlacementPreview? GetPlacementPreview(this ModContext api)
    {
        if (api.CubeBuilder is not { } sample) return null;
        var tool = sample.WithValidTarget();
        string? name = null;
        if (tool.DefinitionId is Guid id && api.BlockDefinitions.TryGetValue(id, out var block))
            name = string.IsNullOrWhiteSpace(block.DisplayName) ? block.Subtype : block.DisplayName;
        return new(PlacementState.From(tool)!.Value, name,
            tool.GridId is long grid ? api.GetGrid(grid)?.Name : null,
            tool.Alignment, tool.PreviewTransform.HasValue);
    }
}
