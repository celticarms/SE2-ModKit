using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Armors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly record struct CubeRender(CubeTopology Topology,string? ArmorModel,BlockCollisionKind? Collision);

    // A block can be shared by several entity definitions. Never select a conflicting binding by load order.
    private static void ReadCubeRenderers(Dictionary<Guid,CubeRender?> renderers)
    {
        foreach(var composition in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<EntityCompositeDefinition>())
        {
            if(composition.Definitions.IsDefaultOrEmpty) continue;
            Guid? block=null;
            CubeRender? binding=null;
            bool ambiguous=false;
            foreach(var part in composition.Definitions)
            {
                if(part is CubeBlockDefinition cube)
                {
                    if(block.HasValue && block!=cube.Guid) { block=null; break; }
                    block=cube.Guid;
                }
                CubeRender current;
                if(part is ArmorBlockDefinition armor)
                {
                    var handle=armor.Model;
                    string? name=handle.TryGetGuid()?.ToString("D");
                    try
                    {
                        if(handle.TryGetFileHandle(out var file) && file.GetName() is { Length:>0 } path)
                            name=Path.GetFileName(path);
                    }
                    catch(Exception) { /* A missing or generated asset can still have a valid binding. */ }
                    current=new(CubeTopology.Armor,name,BlockCollisionKind.Armor);
                }
                else if(part is BlockModelComponentDefinition model)
                {
                    BlockCollisionKind? kind=null;
                    try
                    {
                        kind=(model.OptimizedCollider ?? model.Collider) switch
                        {
                            null=>BlockCollisionKind.None,
                            Keen.VRage.Physics.Colliders.IBoxCollider=>BlockCollisionKind.Box,
                            _=>BlockCollisionKind.Model
                        };
                    }
                    catch(Exception) { /* Keep the model binding even if its collider has not loaded. */ }
                    current=new(CubeTopology.Model,null,kind);
                }
                else continue;
                if(binding.HasValue && binding!=current) ambiguous=true;
                binding=current;
            }
            if(block is not Guid id || binding==null) continue;
            if(renderers.TryGetValue(id,out var known) && known!=binding) ambiguous=true;
            renderers[id]=ambiguous ? null : binding;
        }
    }

    private static CubeGeometry ReadCubeGeometry(CubeBlockDefinition cube,CubeRender? renderer)
    {
        static CubeDamageModifier Damage(ReceivedDamageModifiers? mods) =>
            mods==null ? new(0,1) : new(mods.FlatDamageReduction,mods.DamageMultiplier);
        var mounts=ImmutableArray.CreateBuilder<CubeMount>();
        foreach(var (direction,groups) in cube.MountPointsGroupsPerDirection)
        {
            var normal=Cell(Base6Directions.IntDirections[(int)direction]);
            foreach(var group in groups)
                mounts.Add(new(normal,Cells(group.GroupBoundingBox),
                    group.PrimaryMountPointBox is { } primary ? Cells(primary) : null));
        }
        var occupied=cube.OccupiedGridCellsGroups;
        return new(Cells(cube.BoundingBox),occupied.IsDefaultOrEmpty ? [] : occupied.Select(Cells).ToImmutableArray(),
            mounts.ToImmutable(),cube.Permeability,cube.DeformationResistance,cube.Recipe==null ? null : cube.BuildTime)
        {
            Collision=renderer?.Collision,
            // Match invariant definition keys, never localized display text. Occupancy alone
            // doesn't distinguish a full cube from a slope, railing or empty frame.
            Seal=cube.Permeability ? CellSeal.Open : cube.UIData.Name.TextId.String switch
            {
                "ArmorCubeLight" or "ArmorCubeHeavy" when renderer?.Topology==CubeTopology.Armor => CellSeal.Solid,
                "WindowFlat" or "WindowFlatHalf" or "WallInsertWindowFlat150Name" => CellSeal.Solid,
                "DoorNarrow" => CellSeal.Door,
                _=>CellSeal.Unknown
            },
            Kind=cube.BlockKind?.Name.TextId.String,Topology=renderer?.Topology,ArmorModel=renderer?.ArmorModel,
            ExplosionDamage=Damage(cube.Fragility?.ExplosionDamage),ProjectileDamage=Damage(cube.Fragility?.ProjectileDamage)
        };
    }
}
