using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Untranslated build menu group identity and ordered block definition IDs.</summary>
public sealed record BlockVariantInfo(Guid Id,string Subtype,string DisplayName,ImmutableArray<Guid> Blocks);

/// <summary>Native suit stat range and recharge rate, in the character's own stat units.</summary>
public sealed record SuitResourceInfo(Guid Stat,string Resource,float Capacity,float MaxRate);

/// <summary>Player body settings. Dimensions are in metres. Mass excludes carried items.</summary>
public sealed record CharacterDefinitionInfo(Guid Id,string Subtype,float Height,float CrouchedHeight,float HeadHeight)
{
    public float? Mass { get; init; }
    public float? Radius { get; init; }
    public float? CollisionHeight { get; init; }
    public float? CollisionCrouchedHeight { get; init; }
    public float? MaxHealth { get; init; }
    public float? BaseGroundSpeed { get; init; }
    public float? WalkSpeed { get; init; }
    public float? JogSpeed { get; init; }
    public float? CrouchedSpeed { get; init; }
    public ImmutableArray<SuitResourceInfo> Resources { get; init; }=[];
}

/// <summary>Broad movement states available from the local SE2 character controller.</summary>
public enum CharacterMotion { Unknown, Ground, Crouching, Jetpack, Sitting, Dead }

/// <summary>Classification from the live tool's components, independent of toolbar slot and locale.</summary>
public enum EquippedToolKind { Other,Welder,Grinder,Drill,Gun,Paint }

/// <summary>Local tool entity. ItemId and World can be missing while the model or inventory loads.</summary>
public sealed record EquippedToolInfo(long EntityId,long CharacterId,Guid DefinitionId,Guid? ItemId,
    string Subtype,string Name,EquippedToolKind Kind,bool Active,bool Working,CameraMatrix? World)
{
    public WorldPoint? Position => World is { } m ? new(m.M41,m.M42,m.M43) : null;
    public float? InteractionDistance { get; init; }
    public WeaponReading? Gun { get; init; }
    /// <summary>The native gun convergence point, when supplied, in world metres.</summary>
    public WorldPoint? AimPoint { get; init; }
    /// <summary>Client barrel under the animated tool pose. May differ from the simulation muzzle.</summary>
    public WorldPoint? AnimatedMuzzleWorld { get; init; }
    public bool? AimingDownSights { get; init; }
}

/// <summary>
/// Immutable local body sample. EntityId follows the body across seat changes and changes on respawn.
/// IdentityId follows the player. Missing optional components and unresolved seats are left null.
/// </summary>
public sealed partial record CharacterInfo(long EntityId,long IdentityId,string Name,CameraMatrix World,
    WorldPoint EyePosition,CharacterMotion Motion,bool? IsAlive,float? Health,float? MaxHealth,
    bool? JetpackEnabled,bool? JetpackFuelDepleted,float Height,float? Radius,long? SeatBlockId)
{
    public Guid? DefinitionId { get; init; }
    public float? BaseMass { get; init; }
    /// <summary>Fractions from zero to one. Null when the local simulation exposes no such stat.</summary>
    public float? OxygenLevel { get; init; }
    public float? HydrogenLevel { get; init; }
    public float? EnergyLevel { get; init; }
    private EquippedToolInfo? equippedTool;
    public EquippedToolInfo? EquippedTool
    {
        get => IsAlive!=false && Motion is not (CharacterMotion.Sitting or CharacterMotion.Dead) &&
            equippedTool?.CharacterId==EntityId ? equippedTool : null;
        init => equippedTool=value;
    }
    public WorldPoint Position => new(World.M41,World.M42,World.M43);
}

public sealed partial record SessionInfo
{
    public FrozenDictionary<Guid,CharacterDefinitionInfo> CharacterDefinitions { get; init; }=
        FrozenDictionary<Guid,CharacterDefinitionInfo>.Empty;
    public ImmutableArray<BlockVariantInfo> BlockVariantGroups { get; init; }=[];
    public CharacterInfo? Character { get; init; }
    public ulong LocalPlatformId { get; init; }
    public string? LocalPlayerName { get; init; }
}

public sealed partial class ModContext
{
    /// <summary>The current local character, if a client and its body are available.</summary>
    public CharacterInfo? Character => Session?.Character;
    public FrozenDictionary<Guid,CharacterDefinitionInfo> CharacterDefinitions=>
        Session?.CharacterDefinitions ?? FrozenDictionary<Guid,CharacterDefinitionInfo>.Empty;
    public ImmutableArray<BlockVariantInfo> BlockVariantGroups=>Session?.BlockVariantGroups ?? [];

    public EquippedToolInfo? EquippedTool => Character?.EquippedTool;

    private static EntityInfo DescribeTool(EquippedToolInfo tool) =>
        new(tool.EntityId,0,tool.Name,null,null,null,null) { EquippedTool=tool };

    private static EntityInfo DescribeCharacter(CharacterInfo character) =>
        new(character.EntityId,0,character.Name,null,null,null,null) { Character=character };
}
