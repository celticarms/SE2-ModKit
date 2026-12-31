using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>A native permission sample for the named viewer. Access is unknown until the game
/// supplies an identity and permission service. OwnerId zero indicates unowned.</summary>
public sealed record BlockOwnership(long BlockId,long GridId,long OwnerId,long? ViewerId,
    bool? BasicUse,bool? AdvancedUse,bool? UnrestrictedUse)
{
    internal bool BareBlock { get; init; }
    public string? AccessGroup { get; init; }
    public string? AccessType { get; init; }
    public bool? Friendly { get; init; }
    public bool? Hostile { get; init; }
    public bool? SameFaction { get; init; }
    public bool? Everyone { get; init; }
    public bool? Crew { get; init; }
}

public sealed record GridOwnership(long GridId,long OwnerId,long? ViewerId,bool? CanBuild,bool? CanCopy);
public sealed record FactionInfo(long Id,ImmutableArray<long> Members)
{
    public bool Contains(long identityId) => identityId==Id || Members.Contains(identityId);
}

internal static class OwnershipAccess
{
    internal static readonly ConcurrentDictionary<long,BlockOwnership> Blocks=new();
    internal static readonly ConcurrentDictionary<long,GridOwnership> Grids=new();
    internal static ImmutableArray<FactionInfo> Factions=ImmutableArray<FactionInfo>.Empty;
    internal static bool OwnsBare(long blockId) =>
        ClientAccess.Current?.Session is {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer} &&
        viewer!=0 && Blocks.TryGetValue(blockId,out var b) && b.BareBlock && b.OwnerId==viewer && b.ViewerId==viewer &&
        Grids.TryGetValue(b.GridId,out var g) && g.ViewerId==viewer && g.OwnerId==viewer && g.CanBuild==true;
    internal static bool CanEdit(long blockId) =>
        ClientAccess.Current?.Session.LocalPlayerId is long viewer && viewer!=0 &&
        Blocks.TryGetValue(blockId,out var info) && info.ViewerId==viewer && info.UnrestrictedUse==true;
    internal static void Clear()
    {
        Blocks.Clear();
        Grids.Clear();
        ImmutableInterlocked.InterlockedExchange(ref Factions,[]);
    }
}

public sealed partial class ModContext
{
    public BlockOwnership? GetBlockOwnership(long blockId) =>
        WorldStopping.IsCancellationRequested ? null : OwnershipAccess.Blocks.GetValueOrDefault(blockId);
    public GridOwnership? GetGridOwnership(long gridId) =>
        WorldStopping.IsCancellationRequested ? null : OwnershipAccess.Grids.GetValueOrDefault(gridId);
    public ImmutableArray<FactionInfo> Factions => WorldStopping.IsCancellationRequested ? [] : OwnershipAccess.Factions;
    public FactionInfo? GetFaction(long identityId) => identityId==0 ? null : Factions.FirstOrDefault(f=>f.Contains(identityId));

    /// <summary>Observe changes to one block, including permission changes and removal. Ends at world exit.</summary>
    public IDisposable OnOwnershipChanged(long blockId,Action<BlockOwnership?> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var previous=GetBlockOwnership(blockId);
        return OnClientFrame(_=>
        {
            var current=GetBlockOwnership(blockId);
            if(previous==current) return;
            previous=current;
            changed(current);
        });
    }
}
