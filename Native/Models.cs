using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Keen.VRage.Core;
using Keen.VRage.Physics.Components;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core.Model;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private static string ModelName(ResourceHandle<ModelAsset> model)
    {
        try
        {
            if(model.TryGetFileHandle(out var file) && file.GetName() is { Length:>0 } name)
                return Path.GetFileName(name);
        }
        catch(Exception) { /* A generated model may not have a file locator. */ }
        return model.TryGetGuid()?.ToString("D") ?? model.ToString();
    }

    private static CameraMatrix CopyModelMatrix(Matrix m) =>
        new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
            m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);

    // Index only unambiguous block/model pairs. A placed block supplies fallback bounds
    // if the asset metadata is unavailable when the definition catalog opens.
    private void ReadModelCatalog()
    {
        var candidates=new Dictionary<Guid,BlockModelComponentDefinition?>();
        foreach(var composition in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<EntityCompositeDefinition>())
        {
            if(composition.Definitions.IsDefaultOrEmpty) continue;
            Guid? id=null;
            BlockModelComponentDefinition? model=null;
            bool multiple=false;
            foreach(var part in composition.Definitions)
            {
                if(part is CubeBlockDefinition cube)
                {
                    if(id!=null && id!=cube.Guid) { id=null; break; }
                    id=cube.Guid;
                }
                if(part is BlockModelComponentDefinition current)
                {
                    if(model!=null && model.Guid!=current.Guid) multiple=true;
                    model=current;
                }
            }
            if(id is not Guid key || model==null) continue;
            if(candidates.TryGetValue(key,out var existing) && existing?.Guid!=model.Guid) multiple=true;
            candidates[key]=multiple ? null : model;
        }
        foreach(var (id,model) in candidates)
            if(model!=null) CaptureModel(id,model,null);
        LoaderRuntime.Log($"Model catalog ready: {ModelAccess.ByDefinition.Count} block definitions with asset bounds.");
    }

    private readonly Dictionary<long,CubeBlockComponent> hierarchies=[];
    private readonly ConditionalWeakTable<Entity,SubpartKey> childKeys=new();
    private sealed record SubpartKey(long Id);
    private long nextSubpart=1L<<61;

    private ImmutableArray<ModelSubpart> Children(Entity parent,int depth,long root)
    {
        if(depth>24 || parent.TryGet<HierarchyComponent>() is not { } tree || tree.Children is not { Count:>0 } parts) return [];
        var children=ImmutableArray.CreateBuilder<ModelSubpart>();
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var child in parts)
        {
            if(child.TryGet<ChildTransformComponent>() is not { } pose ||
                child.TryGet<CubeGridComponent>()!=null || child.Components.Any(c=>c is CubeBlockComponent)) continue;
            var id=childKeys.GetValue(child,_=>new(++nextSubpart)).Id;
            if(RenderAccess.Targets.TryGetValue(id,out var target)) PairRenderer(child,root,target);
            var label=child.GetComposition().DebugNameShort;
            if(string.IsNullOrWhiteSpace(label)) label=child.DebugName;
            if(string.IsNullOrWhiteSpace(label)) label="Part";
            string name=label;
            for(int i=2;!names.Add(name);i++) name=label+"#"+i;
            BlockModelInfo? model=null;
            if(child.Components.OfType<ModelComponent>().FirstOrDefault()?.Definition is { } definition)
            {
                if(!ModelAccess.ByDefinition.TryGetValue(definition.Guid,out model))
                {
                    CaptureModel(definition.Guid,definition,null);
                    model=ModelAccess.ByDefinition.GetValueOrDefault(definition.Guid);
                }
            }
            children.Add(new(id,name,CopyModelMatrix(pose.ChildTransform),model,Children(child,depth+1,root)));
        }
        return children.ToImmutable();
    }

    private async Task<bool> MoveSubpart(long blockId,long subpartId,long identity,CameraMatrix m,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=identity || !MayUseUnrestricted(blockId,identity) ||
            !hierarchies.TryGetValue(blockId,out var block) || !ids.ContainsKey(block)) return false;

        // Resolve by identity in the live hierarchy. Never move a grid, block, collider or parent.
        var part=FindChild(block.Entity,0);
        if(part==null || part.TryGet<ChildTransformComponent>() is not { } pose ||
            part.TryGet<HierarchyComponent>()?.Children is { Count:>0 } ||
            part.Components.OfType<ModelComponent>().FirstOrDefault() is not { Collider:null } ||
            part.Components.Any(c=>c is RigidBodyComponent or CharacterPhysicsComponent)) return false;
        var matrix=new Matrix((float)m.M11,(float)m.M12,(float)m.M13,0,
            (float)m.M21,(float)m.M22,(float)m.M23,0,(float)m.M31,(float)m.M32,(float)m.M33,0,
            (float)m.M41,(float)m.M42,(float)m.M43,1);
        if(!RelativeTransform.IsRelativeTransform(matrix)) return false;
        pose.ChildTransform=matrix;
        return true;

        Entity? FindChild(Entity parent,int depth)
        {
            if(depth>24 || parent.TryGet<HierarchyComponent>()?.Children is not { } parts) return null;
            foreach(var child in parts)
            {
                if(!childKeys.TryGetValue(child,out var key) || child.TryGet<CubeGridComponent>()!=null ||
                    child.Components.Any(c=>c is CubeBlockComponent)) continue;
                if(key.Id==subpartId) return child;
                if(FindChild(child,depth+1) is { } found) return found;
            }
            return null;
        }
    }

    private void SampleSubparts()
    {
        PairRenderBlocks();
        foreach(var (id,block) in hierarchies)
        {
            if(!ids.ContainsKey(block))
            {
                hierarchies.Remove(id);
                ModelAccess.Children.TryRemove(id,out _);
                continue;
            }
            try
            {
                var items=Children(block.Entity,0,id);
                if(items.IsEmpty) ModelAccess.Children.TryRemove(id,out _);
                else ModelAccess.Children[id]=items;
            }
            catch(Exception ex) { ModelAccess.Children.TryRemove(id,out _); Report(ex); }
        }
    }

    private void TrackModel(CubeBlockComponent block)
    {
        if(block.Entity.TryGet<HierarchyComponent>()!=null) hierarchies[ids[block]]=block;
        var id=block.Definition.Guid;
        if(ModelAccess.ByDefinition.ContainsKey(id)) return;
        try
        {
            ModelComponent? component=null;
            foreach(var part in block.Entity.Components)
                if(part is ModelComponent model)
                {
                    component=model;
                    if(model is BlockModelComponent) break;
                }
            if(component?.Definition is not { } definition) return;
            CaptureModel(id,definition,block.LocalBounds);
        }
        catch(Exception e) { Report(e); }
    }

    private void CaptureModel(Guid id,ModelComponentDefinition definition,BoundingBox? fallback)
    {
        try
        {
            var modelHandle=definition.Model;
            var bounds=fallback.GetValueOrDefault();
            var sphere=BoundingSphere.CreateFromBoundingBox(bounds);
            bool hasAssetBounds=false;
            try
            {
                if(modelHandle.TryGetMetadata(out AssetModelMetadata metadata))
                {
                    bounds=metadata.BoundingBox;
                    sphere=metadata.BoundingSphere;
                    hasAssetBounds=true;
                }
            }
            catch(Exception) { /* Local block bounds are available even for unstreamed assets. */ }
            if(!hasAssetBounds && fallback==null) return;
            var markers=ImmutableArray.CreateBuilder<ModelMarker>();
            if(!definition.Dummies.IsDefaultOrEmpty)
                foreach(var dummy in definition.Dummies)
                    if(!string.IsNullOrEmpty(dummy.Name))
                        markers.Add(new(dummy.Name,dummy.Type?.DebugNameShort,CopyModelMatrix(dummy.GetMatrix())));
            var stages=ImmutableArray.CreateBuilder<ConstructionStage>();
            if(definition is BlockModelComponentDefinition build && !build.BuildProgressModels.IsDefaultOrEmpty)
                foreach(var stage in build.BuildProgressModels.OrderBy(s=>s.BuildRatioLowerBound))
                    stages.Add(new(stage.BuildRatioLowerBound,stage.Model is { } handle ? ModelName(handle) : null));
            static WorldPoint P(Vector3 point) => new(point.X,point.Y,point.Z);
            ModelAccess.ByDefinition[id]=new(id,ModelName(modelHandle),P(bounds.Min),P(bounds.Max),
                P(sphere.Center),sphere.Radius,hasAssetBounds,markers.ToImmutable(),stages.ToImmutable());
        }
        catch(Exception e) { Report(e); }
    }
}
