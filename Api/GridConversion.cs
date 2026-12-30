namespace SE2ML;

internal static class GridConversion
{
    internal static Func<long,bool,bool,long,CancellationToken,Task<bool>>? Apply;

    // Never release a grid intersecting terrain. The server owns the final anchor test.
    internal static bool AllowsTerrain(bool isStatic,bool needsSupport,bool overlaps) =>
        isStatic ? !needsSupport || overlaps : !overlaps;
}

public sealed partial class ModContext
{
    /// <summary>Request station (true) or ship (false) motion for a locally owned grid.
    /// Pass the positive GridInfo.Id. Success confirms the immediate server reading.
    /// SE2 can subsequently release an unsupported station.</summary>
    public async Task<bool> ConvertGridAsync(long gridId,bool isStatic,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var world=JobStopping;
        if(gridId<=0 || world.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player } || player==0 ||
            GetGridOwnership(gridId) is not { CanBuild:true } grant || grant.OwnerId!=player || grant.ViewerId!=player ||
            GetGrid(gridId) is not { BlockCount:>0,IsStatic:bool expected } grid ||
            grid.Physics is { Motion:RigidBodyMotion.Kinematic } or { HasBody:false } ||
            Volatile.Read(ref GridConversion.Apply) is not { } apply) return false;
        using var token=CancellationTokenSource.CreateLinkedTokenSource(world,cancellationToken);
        return await apply(gridId,expected,isStatic,player,token.Token).ConfigureAwait(false) &&
            !world.IsCancellationRequested && GetGrid(gridId)?.IsStatic==isStatic;
    }
}
