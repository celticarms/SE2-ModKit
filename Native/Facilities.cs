using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.Respawn;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.SafeZones;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // Some standalone blocks only carry the untranslated UI key. Require real medical
    // components as well so a renamed terminal or a survival kit cannot become a medical room.
    private static bool IsMedicalRoom(CubeBlockDefinition block)=>block.BlockKind?.Name.TextId.String=="MedicalRoom" ||
        block.UIData is { } ui && ui.Name.TextId.String=="MedicalRoom";

    private static MedicalRoomSpec MedicalSpec(InteractionStatModifierDefinition modifier,EntityCompositeDefinition composite)
    {
        var health=Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<CharacterLifeComponentDefinition>()
            .Where(d=>d.HealthStat!=null).Select(d=>d.HealthStat.Guid).ToHashSet();
        var rates=ImmutableArray.CreateBuilder<MedicalRate>();
        if(!modifier.Stats.IsDefaultOrEmpty)
            foreach(var stat in modifier.Stats)
                if(stat.Stat!=null && (float)stat.MaxRate>0)
                    rates.Add(new(stat.Stat.Guid,(float)stat.MaxRate,
                        stat.Resource!=null ? ResourceName(stat.Resource) : null,health.Contains(stat.Stat.Guid)));
        return new(modifier.Guid,composite.Definitions.OfType<RespawnPointDefinition>().Any(),rates.ToImmutable());
    }

    private static Func<DeviceInfo>? MedicalReader(CubeBlockComponent block,Func<DeviceKind,DeviceInfo> read)
    {
        if(!IsMedicalRoom(block.Definition)) return null;
        var point=block.Entity.Components.OfType<RespawnPointComponent>().FirstOrDefault();
        bool interaction=block.Entity.Components.OfType<InteractionStatModifierComponent>().Any();
        if(point==null && !interaction) return null;
        return ()=>read(DeviceKind.MedicalRoom) with
        {
            MedicalRoom=new(point==null ? null : DeviceName(block,point.DisplayName),point!=null,interaction)
        };
    }

    // SafeZoneComponent is an independent scene volume. Never assume the nearest grid owns it.
    private static long nextZoneId=1L<<57;
    private readonly Dictionary<Entity,(long Id,SafeZoneComponent Zone)> zones=new(ReferenceEqualityComparer.Instance);
    private void OpenFacilities()
    {
        Volatile.Write(ref SafeZoneAccess.Outside,ImmutableHashSet<long>.Empty);
        SafeZoneAccess.Current.Clear();
        foreach(var entity in Session.Entities) TrackSafeZone(entity);
    }
    private void CloseFacilities()
    {
        Volatile.Write(ref SafeZoneAccess.Outside,ImmutableHashSet<long>.Empty);
        zones.Clear();
        SafeZoneAccess.Current.Clear();
    }
    private void TrackSafeZone(Entity entity)
    {
        if(closed || zones.ContainsKey(entity)) return;
        try
        {
            foreach(var part in entity.Components)
                if(part is SafeZoneComponent zone)
                {
                    var id=Interlocked.Increment(ref nextZoneId);
                    Volatile.Write(ref SafeZoneAccess.Outside,ImmutableHashSet<long>.Empty);
                    zones.Add(entity,(id,zone));
                    SampleZone(id,zone);
                    break;
                }
        }
        catch(Exception ex) { Report(ex); }
    }
    private void ForgetSafeZone(Entity entity)
    {
        if(zones.Remove(entity,out var entry)) SafeZoneAccess.Current.TryRemove(entry.Id,out _);
    }
    private void SyncSafeZones()
    {
        foreach(var (id,zone) in zones.Values) SampleZone(id,zone);
        var outside=ImmutableHashSet.CreateBuilder<long>();
        try
        {
            if(SafeZoneAccess.Current.Count==zones.Count)
                foreach(var (id,entry) in entityGrids)
                {
                    // A sampled build permission alone does not rule out a protected area.
                    if(!OwnershipAccess.Grids.TryGetValue(id,out var grant) || grant.CanBuild!=true) continue;
                    bool protectedGrid=false;
                    foreach(var (_,zone) in zones.Values)
                        if(zone.IsInSafeZone(entry.Grid,SafeZoneComponent.ContainmentTest.IntersectsOrContains))
                        {
                            protectedGrid=true;
                            break;
                        }
                    if(!protectedGrid) outside.Add(id);
                }
            Volatile.Write(ref SafeZoneAccess.Outside,outside.ToImmutable());
        }
        catch(Exception ex)
        {
            Volatile.Write(ref SafeZoneAccess.Outside,ImmutableHashSet<long>.Empty);
            Report(ex);
        }
    }
    private void SampleZone(long id,SafeZoneComponent zone)
    {
        try
        {
            var area=zone.WorldArea;
            if(area.Radius>0 && double.IsFinite(area.Radius) && double.IsFinite(area.Center.X) &&
                double.IsFinite(area.Center.Y) && double.IsFinite(area.Center.Z))
            {
                var sample=new SafeZoneInfo(id,zone.ZoneName ?? "",Point(area.Center),area.Radius);
                if(SafeZoneAccess.Current.GetValueOrDefault(id)!=sample) SafeZoneAccess.Current[id]=sample;
                return;
            }
        }
        catch(Exception ex) { Report(ex); }
        SafeZoneAccess.Current.TryRemove(id,out _);
    }
}
