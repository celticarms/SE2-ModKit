using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Doors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private long nextGroupSample;
    private void OpenTerminalActions() { Volatile.Write(ref ActionAccess.Apply,ApplyTerminalOperation); Volatile.Write(ref GroupBridge.Edit,EditGroup); }
    private static void CloseTerminalActions()
    {
        Volatile.Write(ref GroupBridge.Edit,null); Volatile.Write(ref ActionAccess.Apply,null);
        Volatile.Write(ref ActionAccess.Groups,ImmutableDictionary<long,ImmutableArray<TerminalBlockGroup>>.Empty);
    }

    private void SampleTerminalGroups()
    {
        long now=Environment.TickCount64;
        if(now<nextGroupSample) return;
        nextGroupSample=now+500;
        var snapshot=ImmutableDictionary.CreateBuilder<long,ImmutableArray<TerminalBlockGroup>>();
        foreach(var (id,entry) in entityGrids)
        {
            try
            {
                if(entry.Grid.Entity.TryGet<CubeGridGroupsComponent>() is not { } groups || groups.RootGroups.Count==0) continue;
                var all=ImmutableArray.CreateBuilder<TerminalBlockGroup>();
                var seen=new HashSet<Guid>();
                ImmutableArray<long> Visit(GridGroup group,int depth)
                {
                    if(depth>64 || !seen.Add(group.Id)) return [];
                    var members=new HashSet<long>();
                    foreach(var entity in group.Blocks)
                        foreach(var component in entity.Components)
                            if(component is CubeBlockComponent block && ids.TryGetValue(block,out var blockId))
                                members.Add(blockId);
                    foreach(var child in group.SubGroups) members.UnionWith(Visit(child,depth+1));
                    var blocks=members.Order().ToImmutableArray();
                    all.Add(new(id,group.Id,group.DisplayName ?? "",blocks){ Visible=group.ShowInTerminal, Parent=group.ParentGroup?.Id, HasChildren=group.SubGroups.Count!=0 });
                    return blocks;
                }
                foreach(var group in groups.RootGroups) Visit(group,0);
                if(all.Count!=0) snapshot[id]=all.ToImmutable();
            }
            catch(Exception ex) { Report(ex); }
        }
        Volatile.Write(ref ActionAccess.Groups,snapshot.ToImmutable());
    }

    private async Task<bool> ApplyTerminalOperation(long id,long viewer,TerminalOperation operation,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) &&
            !(operation is TerminalOperation.StartTimer or TerminalOperation.StopTimer or TerminalOperation.TriggerTimer && OwnsTimerGrid(id,viewer)) &&
            !(operation is TerminalOperation.ToggleDoor or TerminalOperation.OpenDoor or TerminalOperation.CloseDoor &&
              powered.TryGetValue(id,out var doorBlock) && OwnsBareMagnet(doorBlock,viewer)) ||
            !powered.TryGetValue(id,out var power) || power.IsDestroyed) return false;

        switch(operation)
        {
            case TerminalOperation.TogglePower:
            case TerminalOperation.PowerOn:
            case TerminalOperation.PowerOff:
                bool enabled=operation==TerminalOperation.TogglePower ? !power.Enabled : operation==TerminalOperation.PowerOn;
                if(power.Enabled!=enabled) power.Enabled=enabled;
                return power.Enabled==enabled;
            case TerminalOperation.ToggleDoor:
            case TerminalOperation.OpenDoor:
            case TerminalOperation.CloseDoor:
                if(!power.Working || power.Entity.TryGet<DoorServerComponent>() is not { } door) return false;
                door.ToggleOpenState(operation==TerminalOperation.ToggleDoor ? null : operation==TerminalOperation.OpenDoor);
                return true;
            case TerminalOperation.StartTimer:
            case TerminalOperation.StopTimer:
            case TerminalOperation.TriggerTimer:
                if(!power.Working || power.Entity.Components.OfType<TimerBlockServerComponent>().Take(2).ToArray() is not [var timer]) return false;
                if(operation==TerminalOperation.StartTimer) timer.Start(true);
                else if(operation==TerminalOperation.StopTimer) timer.Reset();
                else timer.Trigger();
                return true;
            default:return false;
        }
    }
}
