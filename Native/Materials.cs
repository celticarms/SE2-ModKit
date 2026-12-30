using System.Collections.Frozen;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Definitions;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static bool IncludeMaterial(Definition definition) =>
        definition.Guid!=Guid.Empty && definition.DebugName?.Contains("DLC",StringComparison.OrdinalIgnoreCase)!=true &&
        definition.DebugNameShort?.Contains("DLC",StringComparison.OrdinalIgnoreCase)!=true;

    private SessionInfo WithMaterialDefinitions(SessionInfo info)
    {
        var render=new Dictionary<Guid,RenderMaterialInfo>();
        var physical=new Dictionary<Guid,PhysicsMaterialInfo>();
        try
        {
            var manager=Singleton<DefinitionManager>.Instance;
            foreach(var mat in manager.GetDefinitionsOfTypeAndDescendants<MaterialDefinition>())
            {
                try
                {
                    if(!IncludeMaterial(mat)) continue;
                    var kind=mat switch {
                        PBRTransparentMaterialDefinition=>RenderMaterialKind.Transparent,
                        LCDMaterialDefinition=>RenderMaterialKind.Lcd,
                        SafeZoneFieldMaterialDefinition=>RenderMaterialKind.SafeZoneField,
                        _=>RenderMaterialKind.Other
                    };
                    var surface=new RenderMaterialInfo(mat.Guid,SubtypeOf(mat),kind,mat.GetType().Name) {
                        TwoSided=mat.DefaultState?.IsTwoSided,
                        Emissivity=(mat as PBRMaterialDefinition)?.EmissivityMultiplier
                    };
                    render[mat.Guid]=mat switch {
                        PBRTransparentMaterialDefinition glass=>surface with {
                            SpecularArgb=glass.SpecularBaseColor.ToARGB(),FresnelTightness=glass.FresnelTightness
                        },
                        LCDMaterialDefinition screen=>surface with {
                            ScreenAspectRatio=screen.ScreenAspectRatio,ScreenOrientation=screen.Orientation
                        },
                        SafeZoneFieldMaterialDefinition zone=>surface with {
                            RefractiveIndex=zone.RefractiveIndex,Emissivity=zone.EmissivityStrength
                        },
                        _=>surface
                    };
                }
                catch(Exception ex) { Report(ex); }
            }
        }
        catch(Exception ex) { Report(ex); }
        try
        {
            var manager=Singleton<DefinitionManager>.Instance;
            foreach(var mat in manager.GetDefinitionsOfTypeAndDescendants<PhysicsMaterialDefinition>())
            {
                try
                {
                    if(IncludeMaterial(mat))
                        physical[mat.Guid]=new(mat.Guid,SubtypeOf(mat),mat.StaticFriction,mat.DynamicFriction,
                            mat.Restitution,(mat as VoxelPhysicsMaterialDefinition)?.Hardness);
                }
                catch(Exception ex) { Report(ex); }
            }
        }
        catch(Exception ex) { Report(ex); }
        return info with { RenderMaterials=render.ToFrozenDictionary(),PhysicsMaterials=physical.ToFrozenDictionary() };
    }
}
