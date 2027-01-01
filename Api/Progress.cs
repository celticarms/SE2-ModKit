using System.Collections.Immutable;

namespace SE2ML;

public sealed record RewardItem(Guid Item,decimal Amount);
public sealed record RewardInfo(decimal Credits,ImmutableArray<RewardItem> Items,ImmutableArray<Guid> BlockGroups,
    Guid? Stage,bool UpgradesColonization);
public sealed record SectorProgress(Guid Id,string State,int Value,int Maximum,Guid? Stage);
public sealed record ColonyProgress(float SystemProgress,ImmutableArray<SectorProgress> Sectors);
public sealed record ContractChange(ContractInfo? Before,ContractInfo? After);
public enum TransferNoticeKind { Created, Removed, Transferred }
public sealed record TransferNotice(long GridId,TransferNoticeKind Kind,long? From,long? To);
public sealed record TradeReceipt(Guid Item,decimal Amount,bool Buying,float Price,float Balance);
public sealed record TradeLine(Guid Item,decimal Amount,float Price,bool Buying,bool Disabled);
public sealed record TradeWindow(float Balance,float TraderBalance,ImmutableArray<TradeLine> Lines);
public sealed record TraderStock(Guid Item,int BaseStock,int BasePrice);
public sealed record TraderTier(Guid? Stage,int BaseCredits,ImmutableArray<TraderStock> Items);
public sealed record TraderStation(Guid Definition,float SellModifier,ImmutableArray<TraderTier> Tiers);

internal static class Market
{
    internal static Func<CancellationToken,Task<ImmutableArray<TraderStation>>>? Catalog;
    internal static Func<TradeLine?,CancellationToken,Task<TradeWindow?>>? Window;
}

public sealed partial class ModContext
{
    public event Action<TransferNotice>? OwnershipRequestChanged;
    public event Action<TradeReceipt>? TradeCompleted;
    internal void PublishTransfer(TransferNotice notice)
    {
        if(!WorldStopping.IsCancellationRequested)NotifyEach(OwnershipRequestChanged,notice,"Ownership");
    }
    internal void PublishTrade(TradeReceipt receipt)
    {
        if(!WorldStopping.IsCancellationRequested)NotifyEach(TradeCompleted,receipt,"Trade");
    }

    /// <summary>Station definition values. Use the live trade window for current prices.</summary>
    public async Task<ImmutableArray<TraderStation>> ReadTraderCatalogAsync(CancellationToken token=default)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,WorldStopping);
        stop.Token.ThrowIfCancellationRequested();
        return Market.Catalog is {} read ? await read(stop.Token).ConfigureAwait(false) : [];
    }

    public Task<TradeWindow?> ReadTradeWindowAsync(CancellationToken token=default)=>TradeWindowAsync(null,token);

    /// <summary>Ask the open native trade screen to buy or sell a matching stack. Only TradeCompleted confirms success.</summary>
    public async Task<bool> RequestTradeAsync(TradeLine line,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(line);
        if(line.Disabled || line.Amount<=0 || line.Item==Guid.Empty || !float.IsFinite(line.Price) || line.Price<0)return false;
        return await TradeWindowAsync(line,token).ConfigureAwait(false)!=null;
    }

    private async Task<TradeWindow?> TradeWindowAsync(TradeLine? request,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,WorldStopping);
        stop.Token.ThrowIfCancellationRequested();
        return Market.Window is {} read && Session is {LocalOnly:true,IsServer:true,IsDedicated:false}
            ? await read(request,stop.Token).ConfigureAwait(false) : null;
    }

    /// <summary>Initial snapshot followed by sampled mission, objective, progression and contract changes. Dispose to stop.</summary>
    public IDisposable WatchMission(Action<MissionInfo> changed,Action<ContractChange>? contract=null,TimeSpan? interval=null)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var period=interval??TimeSpan.FromSeconds(1);
        if(period<TimeSpan.FromMilliseconds(500))throw new ArgumentOutOfRangeException(nameof(interval));
        MissionInfo? previous=null;
        return Every(period,async ct=>{
            var next=await ReadMissionAsync(ct).ConfigureAwait(false);
            if(next==null || ct.IsCancellationRequested)return;
            var old=previous;
            var changes=ContractChanges(old,next);
            previous=next;
            if(old==null || changes.Length!=0 || old.IsMission!=next.IsMission || old.Playing!=next.Playing ||
                old.Completed!=next.Completed || old.Failed!=next.Failed || old.ContractsEnabled!=next.ContractsEnabled ||
                !old.Objectives.SequenceEqual(next.Objectives) || old.Progress?.SystemProgress!=next.Progress?.SystemProgress ||
                !(old.Progress?.Sectors??[]).SequenceEqual(next.Progress?.Sectors??[]))
                NotifyEach(changed,next,"Mission");
            if(contract!=null)foreach(var item in changes)
                if(!ct.IsCancellationRequested)NotifyEach(contract,item,"Contract");
        });
    }

    internal static ImmutableArray<ContractChange> ContractChanges(MissionInfo? previous,MissionInfo next)
    {
        var before=(previous?.Contracts??[]).ToDictionary(c=>c.Id);
        var changes=ImmutableArray.CreateBuilder<ContractChange>();
        foreach(var c in next.Contracts)
        {
            if(!before.Remove(c.Id,out var old) ||
                (old with { OfferedAt=c.OfferedAt,Reward=c.Reward })!=c ||
                !old.OfferedAt.SequenceEqual(c.OfferedAt) || !Same(old.Reward,c.Reward))
                changes.Add(new(old,c));
        }
        foreach(var old in before.Values)changes.Add(new(old,null));
        return changes.ToImmutable();

        static bool Same(RewardInfo? a,RewardInfo? b)=>a==b || a!=null && b!=null &&
            (a with {Items=b.Items,BlockGroups=b.BlockGroups})==b &&
            a.Items.SequenceEqual(b.Items) && a.BlockGroups.SequenceEqual(b.BlockGroups);
    }
}
