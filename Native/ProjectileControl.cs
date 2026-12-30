using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<bool> ShootProjectile(ProjectileLaunch request,long viewer,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(request.WeaponId,viewer) ||
            permissionBlocks[request.WeaponId].Block is not FunctionalBlockComponent { Working:true } block ||
            block.Entity.Components.OfType<ProjectileWeaponComponent>().FirstOrDefault() is not { } weapon ||
            weapon.LoadedAmmoItem?.Guid!=request.Magazine || weapon.LoadedProjectile is not { } projectile ||
            projectile.Guid!=request.Projectile || block.Entity.TryGet<WorldTransformComponent>() is not { } pose ||
            Session.SessionComponents.TryGet<ProjectileSystemSessionComponent>() is not { } system) return false;

        // Use the current server-side barrel, even if the ship moved between sampling and dispatch.
        var muzzle=weapon.GetProjectileTransform();
        var d=request.Direction;
        var forward=WorldTransform.TransformDirectionInv(new Vector3((float)d.X,(float)d.Y,(float)d.Z),pose.WorldTransform);
        var matrix=Matrix.CreateWorld(muzzle.Position,forward,Vector3.CalculatePerpendicularVector(forward));
        if(!RelativeTransform.IsRelativeTransform(matrix)) return false;
        token.ThrowIfCancellationRequested();
        system.ShootProjectile(projectile,matrix,block.Entity);
        return true;
    }
}
