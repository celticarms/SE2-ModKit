using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using Keen.VRage.Voxels.Storage;
using Keen.VRage.Voxels.Storage.Planet;
using Keen.VRage.Voxels.Storage.StreamedOctree;
using Keen.VRage.Voxels.Utilities;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<Entity,long> voxelIds=new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long,(VoxelStorageComponentBase Component,VoxelMapInfo Info)> voxelSources=[];
    private long voxelId=long.MinValue/4;
    private PlanetTrackerSessionComponent? terrainTracker;

    [ThreadStatic] private static (BlockObserver Owner,long Id,VoxelStorageComponentBase Source)? currentVoxelPin;
    private readonly Dictionary<long,(VoxelStorageComponentBase Source,VoxelMapInfo Info)> voxelPins=[];

    private static IEnumerable<(VoxelMaterialDefinition Material,VoxelSource Source)> PlanetOres(IPlanetBiome biome)
    {
        if(biome.OresByProbability is { ValueCount:>0 } ore)
            foreach(var row in ore.GetValues())
                if(row.Material is { } material) yield return (material,VoxelSource.PlanetDeposit);
        if(biome.BoulderOresByProbability is { Initialized:true } boulders)
            foreach(var row in boulders)
                if(row.Material is { } material) yield return (material,VoxelSource.PlanetBoulder);
    }

    private VoxelGeneratorInfo? ReadGenerator(Entity entity,VoxelPlanetComponent? planet)
    {
        if(planet?.Generator is not { } generator) return null;
        try
        {
            var config=entity.GetComposition()?.Definitions.OfType<PlanetBiomeMapDefinition>().FirstOrDefault();
            var ores=new HashSet<string>(StringComparer.Ordinal);
            if(config?.BiomeMap is { } map)
                foreach(var biome in map.SurfaceBiomes.Cast<IPlanetBiome>().Concat(map.UndergroundBiomes))
                    foreach(var entry in PlanetOres(biome)) ores.Add(SubtypeOf(entry.Material));
            var groups=ImmutableArray.CreateBuilder<VoxelLayerGroup>();
            if(config?.MaterialMap is { } layerMap)
                foreach(var group in layerMap.MaterialMappings)
                {
                    var rules=ImmutableArray.CreateBuilder<ImmutableArray<VoxelLayer>>();
                    foreach(var rule in group.MaterialRules)
                        if(rule.HasLayers)
                            rules.Add(rule.Layers.Where(l=>l.Material!=null)
                                .Select(l=>new VoxelLayer(SubtypeOf(l.Material),l.Depth)).ToImmutableArray());
                    groups.Add(new(group.ColorKey,rules.ToImmutable()));
                }
            return new(generator.Guid,SubtypeOf(generator),generator.Name,
                generator.DefaultMaterial is { } fallback ? SubtypeOf(fallback) : null,
                ores.Order(StringComparer.Ordinal).ToImmutableArray(),groups.ToImmutable());
        }
        catch(Exception ex) { Report(ex); return null; }
    }

    private void OpenVoxels()
    {
        terrainTracker=Session.SessionComponents.TryGet<PlanetTrackerSessionComponent>();
        ImmutableArray<VoxelMaterialInfo> materials=[];
        try
        {
            var manager=Singleton<DefinitionManager>.Instance;
            var yields=new Dictionary<Guid,VoxelMaterialGameDefinition>();
            foreach(var source in manager.GetDefinitionsOfTypeAndDescendants<VoxelMaterialGameDefinition>())
                foreach(var material in source.VoxelMaterialDefinition)
                    yields[material.Guid]=source;
            var sources=new Dictionary<Guid,VoxelSource>();
            var weights=new Dictionary<Guid,int>();
            void Mark(Guid id,VoxelSource kind) => sources[id]=sources.GetValueOrDefault(id)|kind;
            void AddAsteroid(ImmutableArray<VoxelMaterialSpawnInfo> entries,VoxelSource kind)
            {
                if(entries.IsDefaultOrEmpty) return;
                foreach(var entry in entries)
                    if(entry.Material is { } material)
                    {
                        Mark(material.Guid,kind);
                        weights[material.Guid]=Math.Max(weights.GetValueOrDefault(material.Guid),
                            entry.AsteroidGeneratorSpawnProbabilityMultiplier);
                    }
            }
            try
            {
                foreach(var generator in manager.GetDefinitionsOfTypeAndDescendants<VoxelGeneratorDefinition>())
                {
                    AddAsteroid(generator.SurfaceMaterials,VoxelSource.AsteroidSurface);
                    AddAsteroid(generator.DepositMaterials,VoxelSource.AsteroidDeposit);
                }
                foreach(var biome in manager.GetDefinitionsOfTypeAndDescendants<PlanetBiomeDefinition>()
                    .Cast<IPlanetBiome>().Concat(manager.GetDefinitionsOfTypeAndDescendants<UndergroundBiomeDefinition>()))
                    foreach(var entry in PlanetOres(biome)) Mark(entry.Material.Guid,entry.Source);
            }
            catch(Exception ex) { Report(ex); }
            var catalog=ImmutableArray.CreateBuilder<VoxelMaterialInfo>();
            foreach(var m in manager.GetDefinitionsOfTypeAndDescendants<VoxelMaterialDefinition>())
            {
                if(m.Index==VoxelDataConstants.NULL_MATERIAL) continue;
                var name=SubtypeOf(m);
                yields.TryGetValue(m.Guid,out var yield);
                catalog.Add(new(m.Index,m.Guid,name,LabelOf(m.Name,name),yield?.YieldType?.Guid,yield?.YieldAmountPerM)
                {
                    Sources=sources.GetValueOrDefault(m.Guid),MaxAsteroidWeight=weights.GetValueOrDefault(m.Guid),
                    PhysicsMaterialId=m.PhysicsMaterial is { } physical && IncludeMaterial(physical) ? physical.Guid : null,
                    DrillTime=yield?.DrillTime
                });
            }
            materials=catalog.ToImmutable();
        }
        catch(Exception e) { Report(e); }
        foreach(var entity in Session.Entities) TrackVoxel(entity);
        VoxelAccess.Current=new(Maps(),materials);
        Volatile.Write(ref VoxelAccess.Read,ReadVoxelRegion);
        Volatile.Write(ref VoxelAccess.Pin,PinVoxels);
        Volatile.Write(ref VoxelAccess.Intersect,IntersectVoxels);
        Volatile.Write(ref VoxelAccess.Surface,PlanetSurface);
        Session.OnEntityAddedToScene.Add(VoxelAdded);
        Session.OnEntityRemovedFromScene.Add(VoxelRemoved);
    }

    private ImmutableArray<VoxelMapInfo> Maps() => voxelSources.Values.Select(v=>v.Info).ToImmutableArray();

    private bool TrackVoxel(Entity entity)
    {
        foreach(var part in entity.Components)
        {
            if(part is not VoxelStorageComponentBase component) continue;
            try
            {
                if(component.Storage is not { Closed:false,MarkedForClose:false } storage || voxelIds.ContainsKey(entity))
                    return false;
                var size=storage.Size;
                if(size.X<=0 || size.Y<=0 || size.Z<=0 || !(component.VoxelSize>0)) return false;
                var origin=component.StorageToWorldPosition(Vector3I.Zero);
                MatrixD transform=component.ComputeCenteredTransform();
                var id=--voxelId;
                var planet=component as VoxelPlanetComponent;
                var info=new VoxelMapInfo(id,planet?.Id,storage.Name ?? planet?.Name ?? $"Voxel {id}",
                    Cell(size),component.VoxelSize,Point(origin),Point(transform.Right),Point(transform.Up),Point(transform.Backward))
                    { Generator=ReadGenerator(entity,planet) };
                voxelSources.Add(id,(component,info));
                lock(voxelPins) voxelPins.Add(id,(component,info));
                voxelIds.Add(entity,id);
                return true;
            }
            catch(Exception e) { Report(e); }
        }
        return false;
    }

    private void VoxelAdded(Entity entity)
    {
        if(TrackVoxel(entity)) VoxelAccess.Current=VoxelAccess.Current with { Maps=Maps() };
    }
    private void VoxelRemoved(Entity entity)
    {
        if(voxelIds.Remove(entity,out var id) && voxelSources.Remove(id))
        {
            lock(voxelPins) voxelPins.Remove(id);
            VoxelAccess.Current=VoxelAccess.Current with { Maps=Maps() };
        }
    }
    private void CloseVoxels()
    {
        Volatile.Write(ref VoxelAccess.Pin,null);
        Volatile.Write(ref VoxelAccess.Intersect,null);
        lock(voxelPins) voxelPins.Clear();
        Volatile.Write(ref VoxelAccess.Read,null);
        Volatile.Write(ref VoxelAccess.Surface,null);
        VoxelAccess.Current=VoxelCatalog.Empty;
        Session.OnEntityAddedToScene.Remove(VoxelAdded);
        Session.OnEntityRemovedFromScene.Remove(VoxelRemoved);
        terrainTracker=null;
        voxelIds.Clear();
        voxelSources.Clear();
    }

    // TryFindPlanet, unlike the tracker's direct Planets collection, supports parallel readers.
    private VoxelTerrainPoint? PlanetSurface(Guid id,WorldPoint position)
    {
        if(closed || terrainTracker?.TryFindPlanet(id) is not { } found || found.Component==null ||
            found.Lifetime.IsInvalidOrExpired) return null;
        var local=WorldTransform.TransformInv(new Vector3D(position.X,position.Y,position.Z),found.Transform);
        if(local.LengthSquared()<1e-8 || !found.Component.QuerySurfacePosition((Vector3)local,out SampledPlanetPosition sample))
            return null;
        var point=WorldTransform.Transform((Vector3D)sample.SurfacePosition,found.Transform);
        var normal=WorldTransform.TransformDirection(sample.Normal,found.Transform);
        sample.MoveToSurface();
        var material=found.Component.QueryVoxelMaterial(in sample);
        return found.Lifetime.IsInvalidOrExpired ? null : new(Point(point),Point(normal),material?.Index);
    }

    // The registry lock only covers acquisition. Never hold it across a mod callback.
    private bool WithStorage(long id,Action<VoxelStorageComponentBase,VoxelMapInfo,IStorage> read)
    {
        (VoxelStorageComponentBase Source,VoxelMapInfo Info) entry;
        IStorage storage;
        lock(voxelPins)
        {
            if(closed || !voxelPins.TryGetValue(id,out entry) || entry.Source.Lifetime.IsInvalidOrExpired ||
                entry.Source.Storage is not { Closed:false,MarkedForClose:false } current) return false;
            storage=current;
            if(storage is not (ReadWriteLockStorageBase or StreamedOctreeStorage) && !Session.Scene.IsCurrentThreadDCS())
                throw new NotSupportedException("This voxel storage requires the simulation thread.");
            storage.AddReference();
        }
        try
        {
            if(entry.Source.Lifetime.IsInvalidOrExpired || storage.MarkedForClose) return false;
            read(entry.Source,entry.Info,storage);
            return true;
        }
        finally { storage.RemoveReference(); }
    }

    private bool PinVoxels(long id,Action callback) => WithStorage(id,(source,_,_)=>
    {
        var previous=currentVoxelPin;
        currentVoxelPin=(this,id,source);
        try { callback(); }
        finally { currentVoxelPin=previous; }
    });

    private VoxelLineHit? IntersectVoxels(long id,WorldPoint from,WorldPoint to)
    {
        VoxelLineHit? result=null;
        WithStorage(id,(_,map,storage)=>
        {
            Vector3D Local(WorldPoint p)
            {
                var cell=map.ToStorage(p);
                return new(cell.X,cell.Y,cell.Z);
            }
            var ray=new LineD(Local(from),Local(to));
            if(!(ray.Length>0) || !double.IsFinite(ray.Length) ||
                !storage.Intersect(in ray,default,0,out var enter,out var exit) ||
                !double.IsFinite(enter) || !double.IsFinite(exit) || enter>ray.Length || exit<0 || exit<enter) return;
            enter=Math.Max(0,enter);
            var hit=ray.From+ray.Direction*enter;
            result=new(map.ToWorld(hit.X,hit.Y,hit.Z),enter*map.VoxelSize,Math.Min(exit,ray.Length)*map.VoxelSize);
        });
        return result;
    }

    private async Task<VoxelRegion> ReadVoxelRegion(long id,GridCell min,GridCell max,int lod,bool dispatch,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) throw new InvalidOperationException("Voxel scene is closed.");
        if(currentVoxelPin is { } pin && pin.Owner==this && pin.Id==id)
        {
            if(pin.Source.Lifetime.IsInvalidOrExpired || pin.Source.Storage is not { Closed:false,MarkedForClose:false })
                throw new InvalidOperationException("Voxel pin expired.");
            return CopyVoxels(pin.Source,min,max,lod);
        }
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())
        {
            if(!dispatch) throw new NotSupportedException("Use ReadVoxelsAsync outside the server simulation thread.");
            await scene.MoveToDCS();
        }
        token.ThrowIfCancellationRequested();
        if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading || !voxelSources.TryGetValue(id,out var source)
            || source.Component.Storage is not { Closed:false,MarkedForClose:false })
            throw new InvalidOperationException("Voxel storage unavailable.");
        return CopyVoxels(source.Component,min,max,lod);
    }

    private static VoxelRegion CopyVoxels(VoxelStorageComponentBase source,GridCell min,GridCell max,int lod)
    {
        var low=new Vector3I(min.X,min.Y,min.Z);
        var high=new Vector3I(max.X,max.Y,max.Z);
        const StorageDataTypeFlags flags=StorageDataTypeFlags.ContentAndMaterial;
        var data=new StorageData(flags,"SE2ML.ReadVoxels");
        try
        {
            data.Resize(low,high);
            source.ReadRange(ref data,flags,lod,low,high);
            var values=ImmutableArray.CreateBuilder<VoxelCell>(data.SizeLinear);
            for(int z=0;z<data.Size3D.Z;z++)
            for(int y=0;y<data.Size3D.Y;y++)
            for(int x=0;x<data.Size3D.X;x++)
                values.Add(new(data.Content(x,y,z),data.Material(x,y,z)));
            return new(min,max,lod,values.MoveToImmutable());
        }
        finally { data.Dispose(); }
    }
}
