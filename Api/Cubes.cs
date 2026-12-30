using System.Collections.Immutable;

namespace SE2ML;

public enum CubeTopology { Armor, Model }
public enum BlockCollisionKind { None, Box, Model, Armor }

/// <summary>Fixed damage reduction is applied before the multiplier.</summary>
public readonly record struct CubeDamageModifier(float FlatReduction,float Multiplier)
{
    public float Apply(float damage) => Math.Max(0f,damage-FlatReduction)*Multiplier;
}

/// <summary>A rectangular group of attachment cells. Bounds are inclusive, in the definition frame.
/// The mounting face is the outer plane in the direction of Normal. Primary can cover only part of the group.</summary>
public readonly record struct CubeMount(GridCell Normal,CellBounds Bounds,CellBounds? Primary)
{
    public bool Matches(GridCell cell,GridCell normal) => Normal==normal && Bounds.Contains(cell);
}

/// <summary>Native definition coordinates relative to the placement pivot. One cell is 25 cm.
/// ModelOffset is the model origin relative to the bounds centre, in metres. Permeable describes the
/// native block property and cannot prove a sealed room. Missing topology means no unambiguous model binding.</summary>
public sealed record CubeGeometry(CellBounds Bounds,ImmutableArray<CellBounds> Occupied,
    ImmutableArray<CubeMount> Mounts,bool Permeable,float DeformationResistance,float? BuildSeconds)
{
    /// <summary>SE2ML cell model, not a native atmosphere simulation.</summary>
    public CellSeal Seal { get; init; }
    /// <summary>Definition collider. Null indicates a missing or ambiguous model binding.</summary>
    public BlockCollisionKind? Collision { get; init; }
    public CubeTopology? Topology { get; init; }
    public string? ArmorModel { get; init; }
    public string? Kind { get; init; }
    public CubeDamageModifier ExplosionDamage { get; init; }=new(0,1);
    public CubeDamageModifier ProjectileDamage { get; init; }=new(0,1);
    public WorldPoint ModelOffset => new(
        -((double)Bounds.Min.X+Bounds.Max.X)*GridInfo.CellSize/2,
        -((double)Bounds.Min.Y+Bounds.Max.Y)*GridInfo.CellSize/2,
        -((double)Bounds.Min.Z+Bounds.Max.Z)*GridInfo.CellSize/2);

    /// <summary>True if any native attachment group faces this local unit normal.</summary>
    public bool HasMountFace(GridCell normal) => Mounts.Any(m=>m.Normal==normal);

    public bool Occupies(GridCell cell) => Occupied.Any(group=>group.Contains(cell));
    public CubeMount? GetMount(GridCell cell,GridCell normal)
    {
        foreach(var group in Mounts)
            if(group.Matches(cell,normal)) return group;
        return null;
    }
}
