using System.Collections.Immutable;
using System.Collections.Frozen;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static SessionInfo WithCharacterAndVariantDefinitions(SessionInfo info,Dictionary<Guid,BlockDefinitionInfo> blocks)
    {
        try { info=info with { CharacterDefinitions=ReadCharacterDefinitions() }; }
        catch(Exception ex) { LoaderRuntime.Log($"Character definitions unavailable: {ex.Message}"); }
        try { info=info with { BlockVariantGroups=ReadVariantGroups(blocks) }; }
        catch(Exception ex) { LoaderRuntime.Log($"Block groups unavailable: {ex.Message}"); }
        return info;
    }

    private static ImmutableArray<BlockVariantInfo> ReadVariantGroups(Dictionary<Guid,BlockDefinitionInfo> blocks)
    {
        var manager=Singleton<DefinitionManager>.Instance;
        var byKind=manager.GetDefinitionsOfTypeAndDescendants<CubeBlockDefinition>()
            .Where(c=>c.BlockKind!=null && blocks.ContainsKey(c.Guid)).ToLookup(c=>c.BlockKind!.Guid);
        var entries=manager.GetDefinitionsOfTypeAndDescendants<BlockGroupDefinition>()
            .ToDictionary(g=>g.Guid,g=>g);
        var reverse=manager.GetDefinitionsOfTypeAndDescendants<BlockKindDefinition>()
            .Where(k=>!k.BlockGroups.IsDefaultOrEmpty)
            .SelectMany(k=>k.BlockGroups.Select(g=>(g.Guid,Kind:k))).ToLookup(p=>p.Guid,p=>p.Kind);
        var result=ImmutableArray.CreateBuilder<BlockVariantInfo>();
        foreach(var group in entries.Values.OrderBy(g=>g.Order).ThenBy(g=>g.Guid))
        {
            var kinds=(group.BlockKinds.IsDefault ? [] : group.BlockKinds)
                .Concat(reverse[group.Guid].OrderBy(k=>k.OrderingPriority).ThenBy(k=>k.Guid))
                .DistinctBy(k=>k.Guid);
            var ids=ImmutableArray.CreateBuilder<Guid>();
            var seen=new HashSet<Guid>();
            foreach(var kind in kinds)
            {
                // Prefer native toolbar order and retain size variants absent from the tile.
                if(!kind.Blocks.IsDefaultOrEmpty)
                    foreach(var composite in kind.Blocks)
                    {
                        if(composite.Definitions.IsDefaultOrEmpty) continue;
                        foreach(var cube in composite.Definitions.OfType<CubeBlockDefinition>())
                            if(cube.BlockKind?.Guid==kind.Guid && blocks.ContainsKey(cube.Guid) && seen.Add(cube.Guid))
                                ids.Add(cube.Guid);
                    }
                foreach(var cube in byKind[kind.Guid].OrderBy(c=>c.Guid))
                    if(seen.Add(cube.Guid)) ids.Add(cube.Guid);
            }
            if(ids.Count==0) continue;
            string key=group.Name.TextId.String;
            if(string.IsNullOrWhiteSpace(key)) key=group.Guid.ToString("N");
            string label=key;
            try { label=group.Name.EvaluateText(); } catch(Exception) { }
            result.Add(new(group.Guid,key,string.IsNullOrWhiteSpace(label) ? key : label,ids.ToImmutable()));
        }
        return result.ToImmutable();
    }

    private static FrozenDictionary<Guid,CharacterDefinitionInfo> ReadCharacterDefinitions()
    {
        var manager=Singleton<DefinitionManager>.Instance;
        var compositions=manager.GetDefinitionsOfTypeAndDescendants<EntityCompositeDefinition>()
            .Where(c=>!c.Definitions.IsDefaultOrEmpty)
            .SelectMany(c=>c.Definitions.OfType<CharacterDefinition>().Select(d=>(d.Guid,Composite:c)))
            .ToLookup(p=>p.Guid,p=>p.Composite);
        var result=new Dictionary<Guid,CharacterDefinitionInfo>();
        foreach(var def in manager.GetDefinitionsOfTypeAndDescendants<CharacterDefinition>())
        {
            // The client and server can supply different collider definitions. Combine only
            // unambiguous readings. Never treat a skin name as a separate playable body.
            var parts=compositions[def.Guid].SelectMany(c=>c.Definitions).ToArray();
            static T? Unique<T>(IEnumerable<T> values) where T:class
            {
                var found=values.Distinct().Take(2).ToArray();
                return found.Length==1 ? found[0] : null;
            }
            var colliders=parts.OfType<CharacterPhysicsEntityComponentDefinition>();
            var physics=Unique(colliders.Where(p=>p.Simulated)) ?? Unique(colliders);
            var movement=Unique(parts.OfType<CharacterMovementComponentDefinition>());
            var life=Unique(parts.OfType<CharacterLifeComponentDefinition>());
            var resources=ImmutableArray.CreateBuilder<SuitResourceInfo>();
            foreach(var family in parts.OfType<CharacterChargeStatFromSeatResourceDefinition>()
                .Where(x=>x.ConsumedResourceType!=null && x.ChargingStat!=null)
                .GroupBy(x=>ResourceName(x.ConsumedResourceType)))
            {
                var charger=Unique(family);
                if(charger==null || family.Key is not ("Hydrogen" or "Oxygen" or "Electricity")) continue;
                var stat=charger.ChargingStat;
                if(stat.MaxValue>stat.MinValue) resources.Add(new(stat.Guid,family.Key,
                    stat.MaxValue-stat.MinValue,(float)charger.MaxChargingRate));
            }
            var name=def.DebugNameShort;
            if(string.IsNullOrWhiteSpace(name)) name=def.Guid.ToString("N");
            result.Add(def.Guid,new(def.Guid,name,def.CharacterHeight,def.CharacterCrouchedHeight,def.CharacterHeadHeight)
            {
                Radius=physics?.Radius,Mass=physics?.Mass,CollisionHeight=physics?.Height,
                CollisionCrouchedHeight=physics?.HeightCrouched,MaxHealth=life?.HealthStat?.MaxValue,
                BaseGroundSpeed=physics?.BaseGroundVelocity,WalkSpeed=physics?.BaseGroundVelocity*movement?.WalkSpeedMultiplier,
                JogSpeed=physics?.BaseGroundVelocity*movement?.JogSpeedMultiplier,
                CrouchedSpeed=physics?.BaseGroundVelocity*movement?.CrouchSpeedMultiplier,
                Resources=resources.OrderBy(r=>r.Resource,StringComparer.Ordinal).ToImmutableArray()
            });
        }
        return result.ToFrozenDictionary();
    }

    // Only the identity crosses the scene boundary. Do not compare client and server entity references.
    private long? SeatIdentity(SeatComponent? seat)
    {
        if(seat is not { HasPilot:true } || seat.Pilot is not { } pilot) return null;
        foreach(var component in pilot.Components)
            if(component is OwnershipComponent owned && owned.Owner.IsValid()) return (long)owned.Owner;
        var owner=Session.SessionComponents.TryGet<OwnershipSessionComponent>()?.TryGetOwnerOf(pilot);
        return owner is { } identity && identity.IsValid() ? (long)identity : null;
    }
}

public sealed partial class ClientObserver
{
    private Dictionary<Guid,StatDefinition>? characterStats;
    private bool statWarning;
    private (float? Oxygen,float? Hydrogen,float? Energy) ReadSuit(Entity body,CharacterDefinitionInfo? definition)
    {
        if(definition==null || definition.Resources.IsDefaultOrEmpty || Part<StatCollectionComponent>(body) is not { } stats)
            return default;
        float? oxygen=null,hydrogen=null,energy=null;
        try
        {
            characterStats??=Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<StatDefinition>()
                .ToDictionary(d=>d.Guid);
            foreach(var item in definition.Resources)
            {
                if(!characterStats.TryGetValue(item.Stat,out var def) || stats.TryGetStat(def) is not { } reading ||
                    !float.IsFinite(reading.Value) || !(reading.MaxValue>reading.MinValue)) continue;
                var level=Math.Clamp((reading.Value-reading.MinValue)/(reading.MaxValue-reading.MinValue),0,1);
                if(item.Resource=="Hydrogen") hydrogen=level;
                if(item.Resource=="Oxygen") oxygen=level;
                if(item.Resource=="Electricity") energy=level;
            }
        }
        catch(Exception ex)
        {
            if(!statWarning) LoaderRuntime.Log($"Suit stats unavailable: {ex.Message}");
            statWarning=true;
        }
        return (oxygen,hydrogen,energy);
    }

    private Entity? characterBody;
    private sealed record BodyIdentity(long Id);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Entity,BodyIdentity> bodies=new();
    private long nextBodyId=long.MinValue/2, bodyId, bodyOwner, nextBackpack, nextSeat;
    private bool bodyWarning, backpackWarning;
    private long? pilotSeat;
    private string? playerName;

    private readonly InventoryReader inventoryReader=new();
    private void ClearCharacterInventory()
    {
        if(characterBody!=null)
        {
            InventoryAccess.Forget(bodyId);
            if(Volatile.Read(ref BackpackPair.Current) is { } pair && pair.Id==bodyId)
                Interlocked.CompareExchange(ref BackpackPair.Current,null,pair);
        }
        characterBody=null;
        playerName=null;
        pilotSeat=null;
        nextBackpack=nextSeat=0;
    }

    private void SampleBackpack(Entity body)
    {
        if(Environment.TickCount64<nextBackpack) return;
        nextBackpack=Environment.TickCount64+200;
        try
        {
            var samples=body.Components.OfType<InventoryComponent>().OrderBy(i=>i.InventoryIndex)
                .Select(i=>inventoryReader.Capture(i,bodyId)).ToImmutableArray();
            InventoryAccess.Publish(bodyId,samples);
        }
        catch(Exception ex)
        {
            InventoryAccess.Forget(bodyId);
            if(!backpackWarning) LoaderRuntime.Log($"Local character inventory unavailable: {ex.Message}");
            backpackWarning=true;
        }
    }

    private long? FindSeat(long identity)
    {
        if(pilotSeat is long id && DeviceAccess.Current.TryGetValue(id,out var current) &&
            current.PilotIdentityId==identity) return id;
        if(Environment.TickCount64<nextSeat) return null;
        nextSeat=Environment.TickCount64+200;
        foreach(var device in DeviceAccess.Current)
            if(device.Value.PilotIdentityId==identity) return device.Key;
        return null;
    }

    // Some definitions give their components explicit string IDs.
    private static T? Part<T>(Entity entity) where T:class
    {
        foreach(var component in entity.Components) if(component is T part) return part;
        return null;
    }

    private CharacterComponent? FindBody(PlayerControllerComponent controller,long identity)
    {
        foreach(var active in controller.IterateControllables())
        {
            var entity=active.Entity;
            if(Part<CharacterComponent>(entity) is { } body) return body;
            if(Part<SeatComponent>(entity) is { HasPilot:true, Pilot:{ } occupant } &&
                Part<CharacterComponent>(occupant) is { } pilot) return pilot;
        }
        // SE2 may drop control before it removes the dead body. Preserve the final death transition.
        if(bodyOwner==identity && characterBody is { } prior && Session.Entities.Contains(prior) &&
            Part<CharacterLifeComponent>(prior) is { IsAlive:false }) return Part<CharacterComponent>(prior);
        return null;
    }

    private SessionInfo WithCharacter(SessionInfo info,ClientPlayersSessionComponent? players)
    {
        info=info with { Character=null, LocalPlayerName=null, LocalPlatformId=LocalChatSender() };
        try
        {
            if(info.LocalPlayerId is not long identity || players?.LocalPlayerController is not { } controller)
            {
                ClearCharacterInventory();
                return info;
            }
            var character=FindBody(controller,identity);
            if(character?.Entity is not { } body || body.TryGet<WorldTransformComponent>() is not { } transform)
            {
                ClearCharacterInventory();
                return info;
            }
            if(!ReferenceEquals(body,characterBody) || bodyOwner!=identity)
            {
                ClearCharacterInventory();
                characterBody=body;
                bodyOwner=identity;
                // A seat transition can hide the body for a frame without creating a new character.
                bodyId=bodies.GetValue(body,_=>new BodyIdentity(--nextBodyId)).Id;
                Volatile.Write(ref BackpackPair.Current,new(bodyId,new(body)));
            }

            var life=Part<CharacterLifeComponent>(body);
            var movement=Part<CharacterMovementComponent>(body);
            var status=Part<CharacterStatusProviderComponent>(body);
            var collider=Part<CharacterPhysicsEntityComponent>(body);
            var physics=collider?.Definition;
            var world=Copy((MatrixD)transform.WorldTransform);
            var eye=CharacterComponent.GetEyePosition(body);
            var crouch=character.CrouchedEyeHeight!=character.EyeHeight &&
                CharacterComponent.GetEyeHeight(body)==character.CrouchedEyeHeight;
            var motion=life?.IsAlive==false ? CharacterMotion.Dead :
                (movement?.CurrentMovementState ?? status?.CurrentMovementState) switch
                {
                    CharacterMovementState.Ground => crouch ? CharacterMotion.Crouching : CharacterMotion.Ground,
                    CharacterMovementState.Jetpack => CharacterMotion.Jetpack,
                    CharacterMovementState.Sitting => CharacterMotion.Sitting,
                    _ => CharacterMotion.Unknown
                };
            var height=crouch ? physics?.HeightCrouched ?? character.Definition.CharacterCrouchedHeight :
                physics?.Height ?? character.Definition.CharacterHeight;
            pilotSeat=motion==CharacterMotion.Sitting ? FindSeat(identity) : null;
            if(playerName==null)
            {
                try { playerName=Part<PlayerCharacterNameProviderComponent>(body)?.DisplayName.EvaluateText(); }
                catch(Exception) { playerName=identity.ToString(); }
            }

            SampleBackpack(body);
            var definition=info.CharacterDefinitions.GetValueOrDefault(character.Definition.Guid);
            var levels=ReadSuit(body,definition);
            return info with
            {
                LocalPlayerName=playerName,
                Character=new(bodyId,identity,playerName ?? identity.ToString(),world,new(eye.X,eye.Y,eye.Z),
                    motion,life?.IsAlive,life?.Health,life?.MaxHealth,status?.IsJetpackEnabled,
                    movement?.IsJetpackFuelDepleted,height,physics?.Radius,pilotSeat)
                {
                    DefinitionId=character.Definition.Guid,BaseMass=definition?.Mass ?? physics?.Mass,
                    OxygenLevel=levels.Oxygen,HydrogenLevel=levels.Hydrogen,EnergyLevel=levels.Energy,
                    AmbientAir=ReadAir(body),
                    EquippedTool=motion is CharacterMotion.Dead or CharacterMotion.Sitting ? null : SampleTool(body),
                    Physics=collider==null ? null : characterBodies.Read(Session.SessionComponents,body,collider.Motion)
                }
            };
        }
        catch(Exception ex)
        {
            ClearCharacterInventory();
            if(!bodyWarning) LoaderRuntime.Log($"Local character unavailable: {ex.Message}");
            bodyWarning=true;
            return info;
        }
    }
}
