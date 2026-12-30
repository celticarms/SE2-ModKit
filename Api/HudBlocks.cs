using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Construction in recipe order. Mounted and prepaid amounts require the server sample.
/// Available is unallocated local backpack stock for this row, null if no backpack is available.</summary>
public readonly record struct HudBuildItem(Guid Item,string Name,bool Critical,decimal Required,
    decimal? Mounted,decimal? Prepaid,decimal? Available);

/// <summary>Read-only camera target. MissingIndex is the first known shortage, or -1.</summary>
public sealed record HudBlockInfo(long BlockId,long GridId,Guid DefinitionId,string Name,int PCU,
    float CriticalIntegrity,BlockCondition? Condition,float? EffectiveIntegrity,
    ImmutableArray<HudBuildItem> Components,int MissingIndex);

internal static class HudBlockAccess
{
    internal sealed record Target(long Block,long Grid,GridCell Cell,long Time);
    internal sealed record Sample(long Block,float Progress,float Health,float Integrity,
        ImmutableArray<RecipeIngredient> Mounted,ImmutableArray<RecipeIngredient> Prepaid);
    internal static volatile Target? Requested;
    internal static volatile Sample? Latest;
    internal static void Clear() { Requested=null; Latest=null; }
}

public sealed partial class ModContext
{
    private readonly object hudGate=new();
    private CancellationToken hudWorld;
    private long hudFrame;
    private HudBlockInfo? hudBlock;

    /// <summary>First occupied grid cell up to ten metres along the active camera's forward axis.
    /// Sampled on demand every six client frames. This does not test voxel or mesh occlusion.</summary>
    public HudBlockInfo? HudBlock
    {
        get
        {
            lock(hudGate)
            {
                if(Frame is not { Session.Camera:{ } camera } frame) return hudBlock=null;
                var token=WorldStopping;
                if(hudWorld==token && frame.Number>=hudFrame && frame.Number-hudFrame<6) return hudBlock;
                if(hudWorld!=token) hudBlock=null;
                hudWorld=token;
                hudFrame=frame.Number;
                var m=camera.World;
                var from=new WorldPoint(m.M41,m.M42,m.M43);
                var to=new WorldPoint(m.M41-10*m.M31,m.M42-10*m.M32,m.M43-10*m.M33);
                if(RaycastBlocks(from,to) is not { } hit || GetBlock(hit.BlockId) is not { } block ||
                    block.GridId!=hit.GridId || !BlockDefinitions.TryGetValue(block.DefinitionId,out var definition))
                    return hudBlock=null;

                HudBlockAccess.Requested=new(block.Id,block.GridId,hit.Cell,Environment.TickCount64);
                var condition=GetBlockCondition(block.Id);
                var sample=HudBlockAccess.Latest;
                if(sample?.Block!=block.Id || sample.Progress!=condition?.BuildProgress ||
                    sample.Health!=condition?.HealthIntegrity) sample=null;
                var parts=ReadHudComponents(definition.Id,sample,out int missing);
                if(hudBlock!=null && hudBlock.Components.AsSpan().SequenceEqual(parts.AsSpan())) parts=hudBlock.Components;
                var result=new HudBlockInfo(block.Id,block.GridId,definition.Id,definition.DisplayName,definition.PCU,
                    definition.FunctionalRatio,condition,sample?.Integrity,parts,missing);
                if(token.IsCancellationRequested) return hudBlock=null;
                if(result!=hudBlock) hudBlock=result;
                return hudBlock;
            }
        }
    }

    /// <summary>Called on client update when a target appears, changes or disappears. Ends with the world.</summary>
    public IDisposable OnHudBlockChanged(Action<HudBlockInfo?> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        HudBlockInfo? previous=null;
        return OnClientFrame(_=>
        {
            var current=HudBlock;
            if(previous==current) return;
            previous=current;
            callback(current);
        });
    }

    private ImmutableArray<HudBuildItem> ReadHudComponents(Guid definition,HudBlockAccess.Sample? sample,out int missing)
    {
        missing=-1;
        var catalog=RecipeCatalog;
        if(!catalog.Construction.TryGetValue(definition,out var recipe)) return [];
        var backpack=Character is { } body ? GetInventories(body.EntityId) : [];
        var parts=ImmutableArray.CreateBuilder<HudBuildItem>(recipe.Critical.Length+recipe.Optional.Length);
        // The same material may appear in multiple critical and optional groups. Consume each pool once.
        var pools=new Dictionary<Guid,(decimal? mounted,decimal? prepaid,decimal? available)>();
        foreach(var row in recipe.Critical.Concat(recipe.Optional))
        {
            if(!pools.TryGetValue(row.Item,out var stock))
                stock=(sample?.Mounted.Where(x=>x.Item==row.Item).Sum(x=>x.Amount),
                    sample?.Prepaid.Where(x=>x.Item==row.Item).Sum(x=>x.Amount),
                    backpack.Length==0 ? null : backpack.Sum(x=>x.GetAmount(row.Item)));
            decimal? Take(ref decimal? pool,decimal? limit)
            {
                if(pool==null || limit==null) return null;
                decimal used=Math.Clamp(pool.Value,0,limit.Value);
                pool-=used;
                return used;
            }
            decimal? mounted=Take(ref stock.mounted,row.Amount);
            decimal? prepaid=Take(ref stock.prepaid,row.Amount-mounted);
            decimal? available=stock.available;
            decimal? remaining=row.Amount-mounted-prepaid;
            if(missing<0 && remaining>available) missing=parts.Count;
            Take(ref stock.available,remaining);
            pools[row.Item]=stock;
            var name=catalog.Items.GetValueOrDefault(row.Item)?.DisplayName ?? row.Item.ToString("N");
            parts.Add(new(row.Item,name,parts.Count<recipe.Critical.Length,row.Amount,mounted,prepaid,available));
        }
        return parts.MoveToImmutable();
    }
}
