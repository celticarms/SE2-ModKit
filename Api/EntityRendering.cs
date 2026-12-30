using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Normalized HSV channels in [0,1]. This affects the local renderer only.</summary>
public readonly record struct RenderTint(float H,float S,float V)
{
    internal bool Valid => H is >=0 and <=1 && S is >=0 and <=1 && V is >=0 and <=1;
}

/// <summary>A null channel leaves that setting to the game. Transparency 0 is opaque.</summary>
public sealed record EntityRenderStyle(bool? Visible=null,float? Transparency=null,RenderTint? Tint=null,bool? CastShadows=null);

/// <summary>The session-local object token changes when the client replaces the model.
/// Style describes the applied local overrides, not a measurement of camera occlusion.</summary>
public sealed record EntityRenderInfo(uint ObjectId,bool SupportsTint,bool? Shadows,EntityRenderStyle Style);

/// <summary>Linear brightness fraction relative to a mesh's authored emissive strength.</summary>
public sealed record EmissiveStyle(HudColor Color,float Intensity);

public sealed partial class ModContext
{
    /// <summary>Last material override submitted to the local renderer. Null until accepted.</summary>
    public EmissiveStyle? GetAppliedEmission(long id,string part) =>
        EmitterTarget(id)?.Rendered.GetValueOrDefault(part) is {} sample &&
        sample.Lifetime==JobStopping && !sample.Lifetime.IsCancellationRequested?sample.Style:null;

    private RenderAccess.Target? EmitterTarget(long id)
    {
        if(id==0 || JobStopping.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } ||
            GetBlock(id)==null && !RenderAccess.IsSubpart(id)) return null;
        return RenderAccess.Watch(id);
    }

    /// <summary>Request local material discovery. Null until the client samples the block model.</summary>
    public IReadOnlyCollection<string>? GetEmissiveParts(long id)
    {
        if(EmitterTarget(id) is not { } target) return null;
        target.FindEmitters=true;
        return target.Emitters;
    }

    /// <summary>Queue an exact mesh part name. Null relinquishes only the caller's override.</summary>
    public bool TrySetEmissive(long id,string part,EmissiveStyle? style)
    {
        if(string.IsNullOrWhiteSpace(part) || part.Length>256 || style!=null && !(style.Intensity is >=0 and <=1))
            return false;
        if(EmitterTarget(id) is not { } target) return false;
        var token=JobStopping;
        lock(target)
        {
            if(token.IsCancellationRequested || target.Emission.TryGetValue(part,out var old) &&
                old.Lifetime!=token && !old.Lifetime.IsCancellationRequested) return false;
            if(style==null) { target.Emission=target.Emission.Remove(part); return true; }
            if(target.Emitters is { } known && !known.Contains(part) ||
                target.Emission.Count>=64 && !target.Emission.ContainsKey(part)) return false;
            target.FindEmitters=true;
            if(old?.Style!=style || old.Lifetime!=token)
                target.Emission=target.Emission.SetItem(part,new(token,style));
            return true;
        }
    }
    /// <summary>Restore the game's own material selection for parts owned by this mod.</summary>
    public void ResetEmissives(long id)
    {
        if(!RenderAccess.Targets.TryGetValue(id,out var target)) return;
        var token=JobStopping;
        lock(target)
            foreach(var (name,request) in target.Emission)
                if(request.Lifetime==token) target.Emission=target.Emission.Remove(name);
    }

    /// <summary>Raw block paint as HSV mask offsets, independent of local renderer overrides.</summary>
    public (float H,float S,float V)? GetBlockColorMask(long blockId) =>
        !JobStopping.IsCancellationRequested && RenderAccess.Paint.TryGetValue(blockId,out var c)
            ? (c.H,c.S-.8f,c.V-.55f+.1f) : null;

    /// <summary>Request a sample and return the most recent one. Null until a model is available.</summary>
    public EntityRenderInfo? GetEntityRendering(long entityId) =>
        JobStopping.IsCancellationRequested || entityId==0 ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } ? null : RenderAccess.Watch(entityId)?.Sample;

    /// <summary>Queue local visibility, transparency, supported tint and shadow settings.
    /// Pass null to release the mod's override. True means accepted, not yet rendered.</summary>
    public bool TrySetEntityRendering(long entityId,EntityRenderStyle? style)
    {
        var token=JobStopping;
        if(entityId==0 || token.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false }) return false;
        if(style?.Transparency is float t && !(t is >=0 and <=1) ||
            style?.Tint is { Valid:false }) throw new ArgumentOutOfRangeException(nameof(style));
        if(style!=null && Character?.EntityId!=entityId && EquippedTool?.EntityId!=entityId &&
            GetBlock(entityId)==null && !RenderAccess.IsSubpart(entityId)) return false;
        return RenderAccess.Queue(entityId,token,style);
    }
}

internal static class RenderAccess
{
    internal sealed record Request(CancellationToken Lifetime,EntityRenderStyle Style);
    internal sealed record EmissionRequest(CancellationToken Lifetime,EmissiveStyle Style);
    internal sealed record ToolPose(Guid Animation,float Travel,CancellationToken Lifetime,long Stamp,float Degrees);
    internal sealed class Target
    {
        internal volatile ImmutableDictionary<string,EmissionRequest> Rendered=ImmutableDictionary<string,EmissionRequest>.Empty;
        internal volatile ToolPose? Tool;
        internal volatile ToolPose? AppliedTool;
        internal volatile bool FindEmitters;
        internal volatile ImmutableHashSet<string>? Emitters;
        internal volatile ImmutableDictionary<string,EmissionRequest> Emission=ImmutableDictionary<string,EmissionRequest>.Empty;
        internal ImmutableDictionary<string,EmissionRequest> CurrentEmission()
        {
            lock(this)
            {
                foreach(var (part,request) in Emission)
                    if(request.Lifetime.IsCancellationRequested || Emitters is { } known && !known.Contains(part))
                        Emission=Emission.Remove(part);
                return Emission;
            }
        }
        internal volatile Request? Pending;
        internal volatile EntityRenderInfo? Sample;
        internal long LastRead=Environment.TickCount64;
        internal long ParentBlock;
    }
    internal static readonly ConcurrentDictionary<long,RenderTint> Paint=new();
    internal static readonly ConcurrentDictionary<long,Target> Targets=new();

    internal static Target? Watch(long id)
    {
        if(!Targets.TryGetValue(id,out var target))
        {
            if(Targets.Count>=4096) return null;
            target=Targets.GetOrAdd(id,static _=>new());
        }
        Interlocked.Exchange(ref target.LastRead,Environment.TickCount64);
        return target;
    }

    internal static bool IsSubpart(long id)
    {
        static bool Contains(IEnumerable<ModelSubpart> parts,long key) =>
            parts.Any(part=>part.Id==key || (!part.Children.IsEmpty && Contains(part.Children,key)));
        if(Targets.TryGetValue(id,out var target) && Interlocked.Read(ref target.ParentBlock) is long parent &&
            parent!=0 && ModelAccess.Children.TryGetValue(parent,out var siblings)) return Contains(siblings,id);
        foreach(var (root,children) in ModelAccess.Children)
            if(Contains(children,id))
            {
                if(Watch(id) is { } found) Interlocked.Exchange(ref found.ParentBlock,root);
                return true;
            }
        return false;
    }

    internal static bool Queue(long id,CancellationToken owner,EntityRenderStyle? style)
    {
        if(style==null && !Targets.ContainsKey(id)) return true;
        if(Watch(id) is not { } target) return false;
        lock(target)
        {
            if(target.Pending is { } other && other.Lifetime!=owner && !other.Lifetime.IsCancellationRequested)
                return false;
            if(style?.Tint!=null && target.Sample is { SupportsTint:false } ||
                style?.CastShadows!=null && target.Sample is { Shadows:null }) return false;
            target.Pending=style==null ? null : new(owner,style);
            return true;
        }
    }

    internal static void Reset()
    {
        HighlightAccess.Reset();
        Targets.Clear();
        Paint.Clear();
    }
}
