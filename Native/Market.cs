using System.Collections.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.TerminalScreen;
using Keen.Game2.Client.UI.TerminalScreen.Trade;
using Keen.Game2.Simulation.GameSystems.Economy;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.StreamedUI.Terminal.Inventories;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.FailureStrategies;

namespace SE2ML.Native;

internal sealed partial class ClientGui
{
    // Bind requests to the exact UI model seen during the read. A reopened trader invalidates old quotes.
    private sealed record Quote(WeakReference<TradeScreenViewModel> Screen,WeakReference<InventoryItemModel> Item);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TradeLine,Quote> quotes=new();

    private async Task<TradeWindow?> TradeScreenAsync(TradeLine? request,CancellationToken token)
    {
        return await Dispatcher.UIThread.InvokeAsync<TradeWindow?>(()=>
        {
            token.ThrowIfCancellationRequested();
            TerminalScreen screen;
            lock(tracked)
            {
                if(closed || tracked.LastOrDefault(t=>t.Visible)?.Screen is not TerminalScreen current)return null;
                screen=current;
            }
            var trade=screen.GetVisualDescendants().OfType<TradeScreen>().FirstOrDefault(t=>t.IsEffectivelyVisible)?.DataContext as TradeScreenViewModel;
            if(trade is not {HasValidConnection:true,RightInventory:{} right,LeftInventory:{} left})return null;
            var rows=new List<(TradeLine Row, InventoryItemModel Model)>();
            void Add(InventoryItemModel item,bool buying)
            {
                if(item.Definition==null)return;
                rows.Add((new(item.Definition.Guid,(decimal)item.Amount,item.Price,buying,item.Disabled),item));
            }
            foreach(var item in right.InventoryItems)Add(item,true);
            foreach(var container in left.InventoryContainers.Where(c=>!c.IsTrader))
                foreach(var inventory in container.Inventories)
                    foreach(var item in inventory.InventoryItems)Add(item,false);
            var snapshot=new TradeWindow(trade.PlayerBalance,right.CurrentBalance,[..rows.Select(r=>r.Row)]);
            if(request==null)
            {
                foreach(var row in rows)quotes.Add(row.Row,new(new(trade),new(row.Model)));
            }
            else
            {
                if(!quotes.TryGetValue(request,out var quote) || !quote.Screen.TryGetTarget(out var original) ||
                   !ReferenceEquals(trade,original) || !quote.Item.TryGetTarget(out var item) ||
                   !rows.Any(r=>ReferenceEquals(r.Model,item) && r.Row==request) ||
                   trade.IsFromTraderInventory(item)!=request.Buying)return null;
                token.ThrowIfCancellationRequested();
                quotes.Remove(request);
                if(request.Buying)trade.TryBuyItem(item);
                else trade.TrySellItem(item);
            }
            return snapshot;
        });
    }
}

public sealed partial class BlockObserver
{
    private async Task<ImmutableArray<TraderStation>> ReadTraders(CancellationToken token)
    {
        if(closed)return [];
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        if(!CanQuery(token))return [];
        return [..Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<TradingStationDefinition>()
            .Select(d=>new TraderStation(d.Guid,d.SellModifier,[..d.Inventories.Select(t=>
                new TraderTier(t.Stage?.Guid,t.BaseCredits,[..t.Items.Select(i=>new TraderStock(i.Key.Guid,i.Value.Stock,i.Value.Price))]))]))];
    }

    private void ObserveEconomy(bool start)
    {
        var session=Session.SessionComponents;
        if(start)
        {
            Market.Catalog=ReadTraders;
            OwnershipSessionComponent.OnTransferRequestCreatedSignal.Subscribe(session,Created);
            OwnershipSessionComponent.OnTransferRequestRemovedSignal.Subscribe(session,RemovedRequest);
            OwnershipSessionComponent.OnOwnershipTransferredSignal.Subscribe(session,HandedOver);
            TradingServerSessionComponent.OnTradeCompletedSignal.Subscribe(session,Traded);
        }
        else
        {
            Market.Catalog=null;
            OwnershipSessionComponent.OnTransferRequestCreatedSignal.Unsubscribe(session,Created);
            OwnershipSessionComponent.OnTransferRequestRemovedSignal.Unsubscribe(session,RemovedRequest);
            OwnershipSessionComponent.OnOwnershipTransferredSignal.Unsubscribe(session,HandedOver);
            TradingServerSessionComponent.OnTradeCompletedSignal.Unsubscribe(session,Traded);
        }
    }

    private void Traded(Entity session,IdentityId player,ItemDefinition item,float amount,TradeTransferDirection direction,float price,float balance)
    {
        if(closed || player!=LocalIdentity() || !float.IsFinite(amount))return;
        var receipt=new TradeReceipt(item.Guid,(decimal)amount,direction==TradeTransferDirection.TraderToPlayer,price,balance);
        ModManager.Dispatch(c=>c.PublishTrade(receipt));
    }

    private void Created(Entity session,IdentityId from,IdentityId to,SkipOnReplicationFail<Entity> target)
        =>Notice(target.Value,TransferNoticeKind.Created,(long)from,(long)to);
    private void RemovedRequest(Entity session,SkipOnReplicationFail<Entity> target)
        =>Notice(target.Value,TransferNoticeKind.Removed,null,null);
    private void HandedOver(Entity session,Entity target,IdentityId from,IdentityId to)
        =>Notice(target,TransferNoticeKind.Transferred,(long)from,(long)to);
    private void Notice(Entity? entity,TransferNoticeKind kind,long? from,long? to)
    {
        if(closed || entity?.TryGet<CubeGridComponent>() is not {} grid || !grids.TryGetValue(grid,out var key))return;
        var notice=new TransferNotice(key.Id,kind,from,to);
        ModManager.Dispatch(c=>c.PublishTransfer(notice));
    }
}
