using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.InProcess;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;

namespace SE2ML.Native;

// The game uses two DCS scenes. Resolve only exact in-process pairs, never a spatial
// guess. The server passes identity only. All render calls run on the client scene.
internal static class RenderPairs
{
    internal sealed record Pair(WeakReference<Entity> Client,long Block);
    internal static readonly ConditionalWeakTable<RenderAccess.Target,Pair> Current=new();
}

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,CubeBlockComponent> renderBlocks=[];
    private void TrackRenderBlock(CubeBlockComponent block,long id)
    {
        renderBlocks[id]=block;
        try
        {
            CapturePaint(id,block.Color);
            CubeBlockComponent.ColorProperty.Subscribe(block.Entity,PaintChanged);
        }
        catch(Exception ex) { Report(ex); }
    }

    private void PaintChanged(Entity entity,in ColorHSV? value)
    {
        if(closed) return;
        foreach(var component in entity.Components)
            if(component is CubeBlockComponent block && ids.TryGetValue(block,out var id)) CapturePaint(id,value);
    }

    private static void CapturePaint(long id,ColorHSV? paint)
    {
        if(paint is { } c) RenderAccess.Paint[id]=new(c.H,c.S,c.V);
        else RenderAccess.Paint.TryRemove(id,out _);
    }

    private void ForgetRenderBlock(long id)
    {
        if(renderBlocks.Remove(id,out var block))
            try { CubeBlockComponent.ColorProperty.Unsubscribe(block.Entity,PaintChanged); }
            catch(Exception ex) { Report(ex); }
        RenderAccess.Paint.TryRemove(id,out _);
        RenderAccess.Targets.TryRemove(id,out _);
    }

    private void CloseRenderBlocks()
    {
        foreach(var id in renderBlocks.Keys.ToArray()) ForgetRenderBlock(id);
    }

    private void PairRenderBlocks()
    {
        if(RenderAccess.Targets.IsEmpty) return;
        foreach(var (id,target) in RenderAccess.Targets)
            if(renderBlocks.TryGetValue(id,out var block)) PairRenderer(block.Entity,id,target);
    }

    private void PairRenderer(Entity entity,long root,RenderAccess.Target target)
    {
        if(RenderPairs.Current.TryGetValue(target,out var pair) && pair.Client.TryGetTarget(out _)) return;
        try
        {
            var provider=Session.SessionComponents.FirstOrDefault<IInProcessReplicationPairingProvider>();
            if(provider?.GetPairedObject(entity) is { } client)
                RenderPairs.Current.AddOrUpdate(target,new(new(client),root));
        }
        catch(Exception) { /* Not all child compositions have client counterparts. Retry on the next sample. */ }
    }
}

public sealed partial class ClientObserver
{
    // ModelEntity has no public owner lookup for cube blocks. Read the render handle
    // without replacing or disposing engine resources. Unknown layouts stay unavailable.
    private static readonly FieldInfo? blockVisual=typeof(BlockRenderComponent)
        .GetField("_renderer",BindingFlags.Instance|BindingFlags.NonPublic);
    private static readonly FieldInfo? subpartVisual=typeof(BlockSubpartRenderComponent)
        .GetField("_renderer",BindingFlags.Instance|BindingFlags.NonPublic);
    private static readonly EntityRenderStyle defaults=new();
    private readonly Dictionary<long,AppliedVisual> visuals=[];
    private uint nextVisual;
    private bool visualWarning;

    private sealed class AppliedVisual(uint id,bool? shadows)
    {
        internal readonly uint Id=id;
        internal readonly bool? OriginalShadows=shadows;
        internal EntityRenderStyle Last=defaults;
        internal RenderId ModelId;
        internal ColorHSV? Paint;
        internal EmissionLayer? Emission;
    }

    private Entity? ClientVisual(long id,RenderAccess.Target target,SessionInfo info,out long root)
    {
        root=id;
        if(characterBody!=null && info.Character is { } body)
        {
            if(id==body.EntityId) return characterBody;
            if(id==body.EquippedTool?.EntityId && Part<ToolsComponent>(characterBody) is { } tools)
                foreach(var held in new[]{tools.LocalTool,tools.CurrentTool})
                    if(held!=null && bodies.TryGetValue(held,out var identity) && identity.Id==id) return held;
        }
        if(!RenderPairs.Current.TryGetValue(target,out var pair) || !pair.Client.TryGetTarget(out var entity)) return null;
        root=pair.Block;
        if(entity.Scene==Session.Scene && Session.Entities.Contains(entity)) return entity;
        RenderPairs.Current.Remove(target);
        return null;
    }

    private static (ModelEntity Model,BlockModelRenderer? Paint,ModelRenderBaseComponent? Generic) FindVisual(Entity entity)
    {
        foreach(var part in entity.Components)
        {
            var renderer=part switch
            {
                BlockRenderComponent block=>blockVisual?.GetValue(block) as BlockModelRenderer,
                BlockSubpartRenderComponent child=>subpartVisual?.GetValue(child) as BlockModelRenderer,
                _=>null
            };
            if(renderer!=null && renderer.FullRenderModel.IsValid) return (renderer.FullRenderModel,renderer,null);
            if(part is ModelRenderBaseComponent model && model.RenderModelEntity.IsValid)
                return (model.RenderModelEntity,null,model);
        }
        return default;
    }

    private void ApplyEntityRendering(SessionInfo info)
    {
        BeginHighlights(info);
        if(RenderAccess.Targets.IsEmpty) { ClearVisuals(); return; }
        foreach(long stale in visuals.Keys)
            if(!RenderAccess.Targets.ContainsKey(stale)) ForgetVisual(stale);
        if(info is not { LocalOnly:true,IsServer:true,IsDedicated:false }) return;
        foreach(var (id,target) in RenderAccess.Targets)
        {
            try
            {
                var request=target.Pending;
                var desired=request is { Lifetime.IsCancellationRequested:false } ? request.Style : defaults;
                var entity=ClientVisual(id,target,info,out var root);
                if(entity!=null && target.Tool!=null)ApplyToolPose(entity,target);
                var (model,renderer,generic)=entity==null ? default : FindVisual(entity);
                UpdateHighlight(id,model);
                if(model.IsValid)
                {
                    if(!visuals.TryGetValue(id,out var applied) || !applied.ModelId.Equals(model.Id))
                    {
                        ForgetVisual(id);
                        visuals[id]=applied=new AppliedVisual(++nextVisual,generic?.EnableShadows) { ModelId=model.Id };
                    }
                    ApplyEmission(target,applied,renderer);
                    var previous=applied.Last;
                    var style=desired;
                    if(renderer==null && style.Tint!=null) style=style with { Tint=null };
                    if(generic==null && style.CastShadows!=null) style=style with { CastShadows=null };
                    if(previous.Visible!=style.Visible)
                        model.SetRenderFlagsState(RenderFlags.Visible,style.Visible??true);
                    if(previous.Transparency!=style.Transparency)
                        model.SetOpacity(1-(style.Transparency??0));
                    if(previous.CastShadows!=style.CastShadows)
                        generic?.SetShadowsEnabled(style.CastShadows??applied.OriginalShadows??true);
                    ColorHSV? baseColor=RenderAccess.Paint.TryGetValue(root,out var paint)
                        ? new ColorHSV(paint.H,paint.S,paint.V,1) : null;
                    if(renderer!=null && (previous.Tint!=style.Tint || (style.Tint!=null && applied.Paint!=baseColor)))
                        renderer.SetColor(style.Tint is { } tint ? new ColorHSV(tint.H,tint.S,tint.V,1) : baseColor);
                    applied.Paint=baseColor;
                    applied.Last=style;
                    if(target.Sample is not { } old || old.ObjectId!=applied.Id || old.Style!=style ||
                        old.Shadows!=generic?.EnableShadows)
                        target.Sample=new(applied.Id,renderer!=null,generic?.EnableShadows,style);
                }
                else
                {
                    target.Sample=null;
                    target.Emitters=null;
                    ForgetVisual(id);
                }
                if(ReferenceEquals(desired,defaults) && Environment.TickCount64-Interlocked.Read(ref target.LastRead)>3000)
                {
                    lock(target)
                        if(target.Pending is not { Lifetime.IsCancellationRequested:false } &&
                            target.CurrentEmission().IsEmpty &&
                            RenderAccess.Targets.TryRemove(new KeyValuePair<long,RenderAccess.Target>(id,target)))
                            ForgetVisual(id);
                }
            }
            catch(Exception ex)
            {
                target.Sample=null;
                if(!visualWarning) LoaderRuntime.Log($"Entity rendering unavailable: {ex.Message}");
                visualWarning=true;
            }
        }
    }

    private void CloseEntityRendering() { CloseHighlights(); ClearVisuals(); }
}
