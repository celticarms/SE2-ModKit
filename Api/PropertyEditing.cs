namespace SE2ML;

public enum PlayerPermission { BasicUse, AdvancedUse, EditProperties }

public sealed partial class Block
{
    public bool Allows(long playerId,PlayerPermission permission)
    {
        if(!Exists || playerId==0 || context.GetBlockOwnership(Id) is not { } access ||
            access.ViewerId!=playerId) return false;
        return permission switch
        {
            PlayerPermission.BasicUse => access.BasicUse==true,
            PlayerPermission.AdvancedUse => access.AdvancedUse==true,
            PlayerPermission.EditProperties => access.UnrestrictedUse==true,
            _ => false
        };
    }

    public bool CanEditProperties => context.Session is { HasServerAuthority:true,LocalOnly:true,
        LocalPlayerId:long player } && Allows(player,PlayerPermission.EditProperties);

    public Task<bool> TryRenameAsync(string expected,string name,CancellationToken token=default) =>
        CanEditProperties ? context.RenameEntityAsync(Id,expected,name,token) : Task.FromResult(false);

    public async Task<bool> TrySetEnabledAsync(bool expected,bool enabled,CancellationToken token=default)
    {
        if(!CanEditProperties || context.Session?.LocalPlayerId is not long player ||
            Volatile.Read(ref PowerAccess.Edit) is not { } edit) return false;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,world,context.Stopping);
        return await edit(Id,player,expected,enabled,linked.Token).ConfigureAwait(false);
    }
}
