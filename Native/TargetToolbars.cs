using System.Collections.Immutable;
using System.Globalization;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.GameSystems.Toolbars.Actions;
using Keen.Game2.Simulation.GameSystems.Toolbars.Targets;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Weapons;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private async Task<bool> TargetAtReticle(long seat,long player,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || gui?.GameplayInput!=true ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.Character?.SeatBlockId!=seat || session.LocalPlayerId!=player ||
            !DeviceAccess.Current.TryGetValue(seat,out var device) || device.PilotIdentityId!=player || !device.Working ||
            Session.SessionComponents.TryGet<ClientPlayersSessionComponent>() is not { LocalPlayerController:{ } controls } players ||
            (long)players.LocalPlayerIdentity!=player) return false;
        foreach(var current in controls.IterateControllables())
            if(Part<SeatComponent>(current.Entity) is { HasPilot:true } &&
                Part<CubeBlockComponent>(current.Entity)?.Grid?.Entity is { } grid &&
                Part<TargetingGridClientComponent>(grid) is { } targeting)
            {
                targeting.TryTarget();
                return true;
            }
        return false;
    }
}

public sealed partial class BlockObserver
{
    private long? ToolbarBlockId(Entity? entity)
    {
        if(entity!=null)
            foreach(var part in entity.Components)
                if(part is CubeBlockComponent cube && ids.TryGetValue(cube,out long id)) return id;
        return null;
    }

    private GridTargetLock? ReadTargetLock(CubeGridComponent grid)
    {
        try
        {
            if(grid.Entity.TryGet<TargetingGridComponent>() is not { } targeting) return null;
            var distance=grid.Entity.GetComposition()?.Definitions.OfType<TargetingGridDefinition>().FirstOrDefault()?.DetectionRange;
            if(targeting.LockedTarget is not { } target) return new(false,null,distance);
            if(target.TryGet<CubeGridComponent>() is { } body && grids.TryGetValue(body,out var key) &&
                entityGrids.ContainsKey(key.Id)) return new(true,-key.Id,distance);
            return new(true,ToolbarBlockId(target),distance);
        }
        catch(Exception ex) { Report(ex); return null; }
    }

    private static int Branch(Entity owner,BlockToolbarServerComponent bar)
    {
        foreach(var (tag,index) in new[]{("WhenTrueToolbar",0),("WhenFalseToolbar",1),
            ("OnFirstEnteredToolbar",0),("OnLastExitedToolbar",1)})
            if(owner.TryGet<BlockToolbarServerComponent>(StringId.Get(tag))==bar) return index;
        return bar.ToolbarIndex;
    }

    private ControllerSlot? ReadSlot(BlockToolbarServerComponent bar,int page,int index,int branch,int count)
    {
        if((uint)page>=(uint)bar.Tiles.Count || (uint)index>=(uint)bar.Tiles[page].Count ||
            bar.Tiles[page][index] is not ToolbarActionTile tile) return null;
        var (kind,action)=tile.Action switch
        {
            DetailModelButtonToolbarAction button=>(ToolbarActionKind.Button,button.MethodName),
            DetailModelSetToolbarAction set=>(ToolbarActionKind.Set,set.PropertyName),
            DetailModelToggleToolbarAction toggle=>(ToolbarActionKind.Toggle,toggle.PropertyName),
            _=>(ToolbarActionKind.Unknown,tile.Action?.GetType().Name ?? "")
        };
        long? target=tile.Reference is ToolbarActionBlock single ? ToolbarBlockId(single.Block) : null;
        var group=tile.Reference as ToolbarActionGroup;
        var groupName=group?.Group?.DisplayName ?? group?.GroupName?.LastOrDefault();
        var parameter=tile.Action?.Parameter;
        var type=Type.GetTypeCode(parameter?.GetType());
        var value=type is TypeCode.Object or TypeCode.Empty ? null : Convert.ToString(parameter,CultureInfo.InvariantCulture);
        return new(bar.ToolbarIndex,page,index,kind,action ?? "",target,groupName,type,value,
            tile.Reference?.Valid==true && tile.Action?.Valid==true)
        {
            SerializedIndex=checked((page*bar.Definition.TilesCount+index)*count+branch),
            GroupId=group?.Group?.Id
        };
    }

    private readonly Dictionary<long,Action> toolbarListeners=[];
    private readonly HashSet<ControllerSlotChange> pendingSlots=[];
    private void ForgetToolbar(long id)
    {
        if(!toolbarListeners.Remove(id,out var close)) return;
        try { close(); } catch(Exception ex) { Report(ex); }
    }
    private void DispatchSlotChanges()
    {
        if(pendingSlots.Count==0) return;
        var changes=pendingSlots.ToArray();
        pendingSlots.Clear();
        foreach(var change in changes)
            if(toolbarListeners.ContainsKey(change.BlockId) && DeviceAccess.Current.ContainsKey(change.BlockId))
                ModManager.Dispatch(context=>context.Publish(change));
    }
    private Func<DeviceInfo> WithToolbars(CubeBlockComponent block,long id,Func<DeviceInfo> source)
    {
        var bars=block.Entity.Components.OfType<BlockToolbarServerComponent>().Select(b=>(Bar:b,Branch:Branch(block.Entity,b))).ToArray();
        if(bars.Length==0) return source;
        var entity=block.Entity;
        void Changed(Entity sender,int index,ToolbarSelection selection)
        {
            if(closed || sender!=entity) return;
            foreach(var (bar,branch) in bars)
            {
                if(bar.ToolbarIndex!=index) continue;
                int page=selection.ToolbarIndexIndex,slot=selection.TileIndex;
                if((uint)page<(uint)bar.Tiles.Count && (uint)slot<(uint)bar.Definition.TilesCount && branch>=0)
                    pendingSlots.Add(new(id,index,page,slot,slot*bars.Length+branch));
                return;
            }
        }
        ForgetToolbar(id);
        try
        {
            BlockToolbarServerComponent.OnToolbarTileChangedSignal.Subscribe(entity,Changed);
            toolbarListeners[id]=()=>BlockToolbarServerComponent.OnToolbarTileChangedSignal.Unsubscribe(entity,Changed);
        }
        catch(Exception ex) { Report(ex); }
        ImmutableArray<ControllerSlot> previous=[];
        return () =>
        {
            var device=source();
            try
            {
                var slots=ImmutableArray.CreateBuilder<ControllerSlot>();
                foreach(var (bar,branch) in bars)
                    for(int page=0;page<bar.Tiles.Count;page++)
                    for(int index=0;index<bar.Tiles[page].Count;index++)
                        if(ReadSlot(bar,page,index,branch,bars.Length) is { } slot) slots.Add(slot);
                if(!slots.SequenceEqual(previous)) previous=slots.ToImmutable();
                return device with { ControllerSlots=previous };
            }
            catch(Exception ex) { Report(ex); return device; }
        };
    }

    private bool activatingSlot;
    private async Task<bool> TriggerSlot(long id,long viewer,ControllerSlot slot,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || activatingSlot || triggering ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            !powered.TryGetValue(id,out var block) || block.IsDestroyed || !block.Working ||
            slot.Kind==ToolbarActionKind.Unknown || !slot.Valid ||
            (slot.BlockId is null && slot.GroupId is null) || slot.ParameterType==TypeCode.Object) return false;
        var bars=block.Entity.Components.OfType<BlockToolbarServerComponent>().ToArray();
        var selected=bars.SingleOrDefault(b=>b.ToolbarIndex==slot.Toolbar);
        if(selected==null || ReadSlot(selected,slot.Page,slot.Index,Branch(block.Entity,selected),bars.Length)!=slot)
            return false;
        activatingSlot=true;
        try { selected.ActivateTile(new ToolbarSelection(slot.Page,slot.Index)); }
        finally { activatingSlot=false; }
        return true;
    }
}
