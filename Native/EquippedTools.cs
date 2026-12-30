using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private bool toolWarning,muzzleWarning,animatedMuzzleWarning;

    private EquippedToolInfo? SampleTool(Entity body)
    {
        try
        {
            if(Part<ToolsComponent>(body) is not { } tools) return null;
            // A local, temporary tool can differ from the replicated selection.
            var current=tools.CurrentTool;
            var entity=tools.LocalTool ?? current;
            if(entity==null) return null;
            var tool=Part<ToolComponent>(entity);
            if(tool==null && current!=null && current!=entity)
            {
                entity=current;
                tool=Part<ToolComponent>(entity);
            }
            if(tool==null || tool.Holder is { } holder && holder!=body) return null;
            var integrity=Part<IntegrityToolComponent>(entity)?.Definition;
            var gun=Part<GunToolComponent>(entity);
            var kind=integrity?.IntegrityChange switch
            {
                >0 => EquippedToolKind.Welder,
                <0 => EquippedToolKind.Grinder,
                _ when gun!=null => EquippedToolKind.Gun,
                _ when Part<DrillToolComponent>(entity)!=null => EquippedToolKind.Drill,
                _ when Part<PaintToolComponent>(entity)!=null => EquippedToolKind.Paint,
                _ => EquippedToolKind.Other
            };
            var transform=Part<WorldTransformComponent>(entity);
            var id=bodies.GetValue(entity,_=>new BodyIdentity(--nextBodyId)).Id;
            var subtype=tool.ToolName.String;
            if(string.IsNullOrEmpty(subtype)) subtype=tool.Definition.DisplayName.TextId.String;
            if(string.IsNullOrEmpty(subtype)) subtype=tool.Definition.Guid.ToString("D");
            var name=tool.Definition.DisplayName.EvaluateText();
            var matches=current==null || entity==current ||
                Part<ToolComponent>(current)?.Definition.Guid==tool.Definition.Guid;
            var item=matches ? tools.CurrentToolItem?.Guid : null;
            return new(id,bodyId,tool.Definition.Guid,item,subtype,string.IsNullOrEmpty(name) ? subtype : name,
                kind,tool.IsActive,tool.IsWorking,transform==null ? null : Copy((MatrixD)transform.WorldTransform))
            {
                InteractionDistance=integrity?.MaxInteractionDistance ??
                    Part<PaintToolControllableComponent>(entity)?.Definition.MaxPaintDistance,
                AimPoint=gun?.AimPoint is { } target ? new(target.X,target.Y,target.Z) : null,
                AimingDownSights=gun?.IsAimingDownSights,
                AnimatedMuzzleWorld=gun==null ? null : AnimatedMuzzle(entity),
                Gun=gun==null ? null : ReadGun(body,gun,transform)
            };
        }
        catch(Exception ex)
        {
            if(!toolWarning) LoaderRuntime.Log($"Local equipped tool unavailable: {ex.Message}");
            toolWarning=true;
            return null;
        }
    }

    private WorldPoint? AnimatedMuzzle(Entity tool)
    {
        try
        {
            if(Part<GunToolControllableComponent>(tool) is { } controller)
            {
                var p=controller.MuzzleWorldPosition;
                return new(p.X,p.Y,p.Z);
            }
        }
        catch(Exception ex)
        {
            if(!animatedMuzzleWarning) LoaderRuntime.Log($"Animated muzzle unavailable: {ex.Message}");
            animatedMuzzleWarning=true;
        }
        return null;
    }

    private WeaponReading ReadGun(Entity body,GunToolComponent gun,WorldTransformComponent? transform)
    {
        var item=gun.LoadedAmmoItem?.Guid;
        var ammo=item is Guid itemId && gun.LoadedAmmoType is { } type && gun.LoadedProjectile is { } projectile ?
            BlockObserver.DescribeAmmo(itemId,type,projectile) : null;
        // Only use the character backpack when its native index is unambiguous.
        int? slot=null;
        foreach(var part in body.Components)
        {
            if(part is not InventoryComponent inventory) continue;
            if(slot!=null) { slot=null; break; }
            slot=inventory.InventoryIndex;
        }
        var reading=BlockObserver.SampleClip(gun,new WeaponReading(gun.IsShooting,false,gun.IsReloading,gun.IsOnLastShot,item,ammo,slot,null));
        try
        {
            var muzzle=gun.GetProjectileTransform();
            return reading with { MuzzleLocal=Copy((MatrixD)(Matrix)muzzle),
                MuzzleWorld=transform==null ? null : Copy(muzzle*transform.WorldTransform) };
        }
        catch(Exception ex)
        {
            if(!muzzleWarning) LoaderRuntime.Log($"Local gun muzzle unavailable: {ex.Message}");
            muzzleWarning=true;
            return reading;
        }
    }
}
