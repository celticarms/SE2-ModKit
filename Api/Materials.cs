using System.Collections.Frozen;

namespace SE2ML;

public enum RenderMaterialKind { Other, Transparent, Lcd, SafeZoneField }

/// <summary>Loaded render definition metadata. Native handles and texture files stay inside the game.</summary>
public sealed record RenderMaterialInfo(Guid Id,string Subtype,RenderMaterialKind Kind,string Template)
{
    public bool? TwoSided { get; init; }
    public float? Emissivity { get; init; }
    public uint? SpecularArgb { get; init; }
    public float? FresnelTightness { get; init; }
    public float? ScreenAspectRatio { get; init; }
    public int? ScreenOrientation { get; init; }
    public float? RefractiveIndex { get; init; }
}

/// <summary>Contact coefficients for a loaded physics material. Hardness is specific to voxels.</summary>
public sealed record PhysicsMaterialInfo(Guid Id,string Subtype,float StaticFriction,float DynamicFriction,
    float Restitution,int? Hardness=null);

public sealed partial record SessionInfo
{
    public FrozenDictionary<Guid,RenderMaterialInfo> RenderMaterials { get; init; }=FrozenDictionary<Guid,RenderMaterialInfo>.Empty;
    public FrozenDictionary<Guid,PhysicsMaterialInfo> PhysicsMaterials { get; init; }=FrozenDictionary<Guid,PhysicsMaterialInfo>.Empty;
}

public sealed partial class ModContext
{
    public FrozenDictionary<Guid,RenderMaterialInfo> RenderMaterials =>
        Session?.RenderMaterials ?? FrozenDictionary<Guid,RenderMaterialInfo>.Empty;
    public FrozenDictionary<Guid,PhysicsMaterialInfo> PhysicsMaterials =>
        Session?.PhysicsMaterials ?? FrozenDictionary<Guid,PhysicsMaterialInfo>.Empty;
}
