namespace SE2ML;

internal static class EntityNaming
{
    internal static Func<long,string,string,long,CancellationToken,Task<bool>>? Apply;
}

public sealed partial class ModContext
{
    /// <summary>Rename a locally owned grid (negative GridInfo.EntityId) or unrestricted
    /// terminal block (positive block ID). A stale name or unavailable target returns false.</summary>
    public async Task<bool> RenameEntityAsync(long entityId,string expectedName,string newName,
        CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(expectedName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if(newName.Length>64 || newName.Any(char.IsControl))
            throw new ArgumentException("Use up to 64 printable characters.",nameof(newName));
        cancellationToken.ThrowIfCancellationRequested();
        if(entityId is 0 or long.MinValue || JobStopping.IsCancellationRequested ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player } || player==0 ||
            Volatile.Read(ref EntityNaming.Apply) is not { } apply) return false;
        if(entityId<0)
        {
            if(GetGrid(-entityId)?.Name!=expectedName ||
                GetGridOwnership(-entityId) is not { CanBuild:true } grant ||
                grant.OwnerId!=player || grant.ViewerId!=player) return false;
        }
        else if(GetBlock(entityId)==null || GetDevice(entityId)?.Name!=expectedName ||
            !BlockSystems.CanEdit(this,entityId)) return false;
        using var token=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        return await apply(entityId,expectedName,newName,player,token.Token).ConfigureAwait(false);
    }
}
