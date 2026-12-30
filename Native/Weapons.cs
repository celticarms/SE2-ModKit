using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    internal static AmmoSpec DescribeAmmo(Guid item,AmmoDefinition ammo,ProjectileDefinition projectile)
        => DescribeProjectile(projectile,item,ammo.Capacity);

    internal static AmmoSpec DescribeProjectile(ProjectileDefinition projectile,Guid item=default,int capacity=0)
    {
        var simulated=projectile as SimulatedProjectileDefinition;
        var instant=projectile as HitscanProjectileDefinition;
        var blast=simulated?.ExplosionDefinition;
        var direct=default(ProjectileDamage);
        var splash=default(ProjectileDamage);
        foreach(var pair in projectile.DamageTypeToDamage) SetChannel(ref direct,pair.Key.Guid,pair.Value);
        if(blast!=null)
            foreach(var pair in blast.DamageTypeToDamage) SetChannel(ref splash,pair.Key.Guid,pair.Value);
        return new(item,projectile.Guid,capacity,projectile.Range,simulated?.Velocity,instant!=null)
        {
            VisualsId=projectile.Visuals?.Guid,
            TracerEffectId=(projectile.Visuals as Keen.Game2.Client.GameSystems.ProjectileSystems.ProjectileVisualsDefinition)?.TracerEffect?.Guid,
            HitImpulse=instant?.Impulse,
            ExplosionRadius=blast?.ExplosionRadius,
            Flight=simulated==null ? null : new(simulated.Mass,simulated.Acceleration,simulated.MaxVelocity,
                simulated.Lifetime,projectile.Integrity),
            DirectDamage=direct,BlastDamage=splash,AffectedByGravity=simulated?.IsAffectedByBulletDrop==true
        };
    }

    // Vanilla damage type definition IDs are independent of display language. Unrecognized
    // types stay unset rather than being conflated with block or player damage.
    private static readonly Guid blockDamageType=new("235c92de-c788-46f2-aab0-972b2e305115");
    private static readonly Guid playerDamageType=new("a28e367b-9919-4601-99f6-d333fcbdb0ba");
    private static readonly Guid criticalDamageType=new("086749bf-91d2-4089-b62e-71764eb54fc2");
    private static readonly Guid npcDamageType=new("798fe06a-94c8-4b50-9732-c7e957941646");
    private static readonly Guid npcCriticalDamageType=new("b10eb750-79e5-4393-84d7-55a535184fa2");
    private static void SetChannel(ref ProjectileDamage data,Guid type,float amount)
    {
        if(type==blockDamageType) data=data with { Block=amount };
        else if(type==playerDamageType) data=data with { Character=amount };
        else if(type==criticalDamageType) data=data with { Critical=amount };
        else if(type==npcDamageType) data=data with { Npc=amount };
        else if(type==npcCriticalDamageType) data=data with { NpcCritical=amount };
    }

    private static CameraMatrix WeaponMatrix(MatrixD m) =>
        new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
            m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);

    internal static WeaponReading SampleClip(ProjectileWeaponBaseComponent gun,WeaponReading reading)
    {
        if(!gun.Entity.Data.TryGet(out ProjectileWeaponBaseComponent.ProjectileWeaponData clip)) return reading;
        return reading with
        {
            LoadedRounds=clip.Ammo>=0 ? clip.Ammo : null,
            UnlimitedAmmo=clip.HasUnlimitedAmmo,
            LoadedProjectile=reading.LoadedProjectile is { } shot ? shot with { Recoil=clip.Recoil } : null
        };
    }

    private Func<DeviceInfo> WeaponReader(CubeBlockComponent block,long id,ProjectileWeaponComponent weapon,
        Func<DeviceKind,DeviceInfo> read)
    {
        var kind=block.Definition.BlockKind?.Name.TextId.String switch
        {
            "WeaponGatlingCannon"=>DeviceKind.GatlingGun,
            "WeaponRocketLauncherBlock"=>DeviceKind.RocketLauncher,
            "WeaponGatlingTurret"=>DeviceKind.GatlingTurret,
            "WeaponRocketTurret"=>DeviceKind.RocketTurret,
            "WeaponInteriorTurret"=>DeviceKind.InteriorTurret,
            _=>DeviceKind.ProjectileWeapon
        };
        var entity=block.Entity;
        var turret=entity.Components.OfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons.AutoTargetingComponent>().FirstOrDefault();
        int? inventory=entity.TryGet<InventoryComponent>(ProjectileWeaponComponent.INVENTORY_TAG)?.InventoryIndex;
        if(inventory==null)
        {
            var slots=entity.Components.OfType<InventoryComponent>().Take(2).ToArray();
            if(slots.Length==1) inventory=slots[0].InventoryIndex;
        }

        return ()=>
        {
            var previous=DeviceAccess.Current.GetValueOrDefault(id)?.Weapon;
            var item=weapon.LoadedAmmoItem?.Guid;
            var ammo=item is Guid itemId && weapon.LoadedAmmoType is { } type &&
                weapon.LoadedProjectile is { } projectile ? DescribeAmmo(itemId,type,projectile) : null;
            var state=SampleClip(weapon,new WeaponReading(weapon.IsShooting,weapon.ConstantShooting,weapon.IsReloading,
                weapon.IsOnLastShot,item,ammo,inventory,previous?.LastShotGameTime));
            // A model can stream independently of a functional block. Never lose weapon state for a missing muzzle.
            try
            {
                var muzzle=weapon.GetProjectileTransform();
                state=state with { MuzzleLocal=CopyModelMatrix((Matrix)muzzle),
                    MuzzleWorld=entity.TryGet<WorldTransformComponent>() is { } transform ?
                        WeaponMatrix(muzzle*transform.WorldTransform) : null };
            }
            catch(Exception ex) { Report(ex); }
            return read(kind) with { Weapon=state, Turret=turret==null ? null : ReadTurret(turret) };
        };
    }

    private void WatchWeapon(CubeBlockComponent block,long id)
    {
        if(!DeviceAccess.Current.TryGetValue(id,out var first) || first.Weapon==null) return;
        var entity=block.Entity;
        void Notify(WeaponEventKind kind)
        {
            if(closed || !ids.TryGetValue(block,out var current) || current!=id ||
                !instruments.TryGetValue(id,out var read)) return;
            try
            {
                var device=read();
                if(device.Weapon is not { } state) return;
                state=kind switch
                {
                    WeaponEventKind.ShotFired => state with
                    { LastShotGameTime=Session.SessionComponents.TryGet<GameTimeSessionComponent>()?.CurrentGameTime },
                    WeaponEventKind.ReloadStarted => state with { IsReloading=true },
                    WeaponEventKind.ReloadEnded => state with { IsReloading=false },
                    WeaponEventKind.ShootingStarted => state with { IsShooting=true },
                    WeaponEventKind.ShootingStopped => state with { IsShooting=false },
                    _ => state
                };
                DeviceAccess.Current[id]=device with { Weapon=state };
                var change=new WeaponEvent(id,kind,state);
                ModManager.Dispatch(context=>context.Publish(change));
            }
            catch(Exception ex) { Report(ex); }
        }

        void Fired(Entity _) => Notify(WeaponEventKind.ShotFired);
        void Empty(Entity _) => Notify(WeaponEventKind.OutOfAmmunition);
        void Reload(Entity _,bool active) => Notify(active ? WeaponEventKind.ReloadStarted : WeaponEventKind.ReloadEnded);
        void Shooting(Entity _,in bool value) => Notify(value ? WeaponEventKind.ShootingStarted : WeaponEventKind.ShootingStopped);

        void Listen(Action subscribe,Action disconnect)
        {
            try
            {
                subscribe();
                void Dispose() { try { disconnect(); } catch(Exception ex) { Report(ex); } }
                listeners[id]=listeners.GetValueOrDefault(id)+(Action)Dispose;
            }
            catch(Exception ex) { Report(ex); }
        }
        // The origin-carrying signal may accompany ShotFired. Subscribe to a single shot source.
        Listen(()=>ProjectileWeaponBaseComponent.ShotFiredSignal.Subscribe(entity,Fired),
            ()=>ProjectileWeaponBaseComponent.ShotFiredSignal.Unsubscribe(entity,Fired));
        Listen(()=>ProjectileWeaponBaseComponent.ReloadingSignal.Subscribe(entity,Reload),
            ()=>ProjectileWeaponBaseComponent.ReloadingSignal.Unsubscribe(entity,Reload));
        Listen(()=>ProjectileWeaponBaseComponent.OutOfAmmunitionSignal.Subscribe(entity,Empty),
            ()=>ProjectileWeaponBaseComponent.OutOfAmmunitionSignal.Unsubscribe(entity,Empty));
        Listen(()=>ProjectileWeaponBaseComponent.IsShootingProperty.Subscribe(entity,Shooting),
            ()=>ProjectileWeaponBaseComponent.IsShootingProperty.Unsubscribe(entity,Shooting));
    }
}
