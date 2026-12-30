namespace SE2ML;

/// <summary>Damage entering the block, in hit points. Attacker and type are supplied only for attributed calls.</summary>
public sealed record BlockDamage(long BlockId,float Amount,string Type="Unknown",long AttackerId=0,string? ExtraInfo=null)
{
    public bool FromMod { get; internal init; }
}

/// <summary>Only SE2ML requests can be amended. SE2's own signal carries a copy of the damage.</summary>
public sealed class BlockDamageRequest
{
    internal BlockDamageRequest(BlockDamage hit) => Hit=hit;
    public BlockDamage Hit { get; private set; }
    private bool open=true;
    public bool CanModify => open && Hit.FromMod;
    public bool TrySetAmount(float amount)
    {
        if(!CanModify || !float.IsFinite(amount) || amount<0) return false;
        Hit=Hit with { Amount=amount };
        return true;
    }
    internal void Finish() => open=false;
}

internal static class DamageAccess
{
    internal static Func<BlockDamage,long,bool,CancellationToken,Task<bool>>? Apply;
    internal static BlockDamage Filter(BlockDamage hit,Action<BlockDamageRequest> publish)
    {
        var request=new BlockDamageRequest(hit);
        try { publish(request); }
        finally { request.Finish(); }
        return request.Hit;
    }
}

public sealed partial class ModContext
{
    public event Action<BlockDamageRequest>? BeforeBlockDamage;
    public event Action<BlockDamage>? AfterBlockDamage;
    public event Action<BlockDamage>? BlockDestroyed;
    internal void BeforeDamage(BlockDamageRequest hit) => NotifyEach(BeforeBlockDamage,hit,"Before block damage");
    internal void AfterDamage(BlockDamage hit) => NotifyEach(AfterBlockDamage,hit,"After block damage");
    internal void Destroyed(BlockDamage hit) => NotifyEach(BlockDestroyed,hit,"Block destruction");

    /// <summary>Request a real, potentially destructive hit on a locally owned block. False for cancellation or denial.</summary>
    public async Task<bool> ApplyBlockDamageAsync(BlockDamage hit,CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        return await Damage(hit,true,linked.Token).ConfigureAwait(false);
    }

    /// <summary>Simulation thread only. Never waits for another thread to service a request.</summary>
    public bool ApplyBlockDamage(BlockDamage hit) => Damage(hit,false,JobStopping).GetAwaiter().GetResult();

    private Task<bool> Damage(BlockDamage hit,bool dispatch,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(hit);
        if(hit.BlockId<=0 || !float.IsFinite(hit.Amount) || hit.Amount<=0 || string.IsNullOrWhiteSpace(hit.Type))
            throw new ArgumentOutOfRangeException(nameof(hit));
        if(Session is not { LocalOnly:true, IsServer:true, IsDedicated:false, LocalPlayerId:long player } ||
            player==0 || GetBlockOwnership(hit.BlockId) is not { } access ||
            access.ViewerId!=player || access.OwnerId!=player) return Task.FromResult(false);
        var apply=Volatile.Read(ref DamageAccess.Apply) ?? throw new NotSupportedException("No native block damage service.");
        return apply(hit with { FromMod=true },player,dispatch,token);
    }
}
