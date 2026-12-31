using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<bool> EditGroup(long player,TerminalBlockGroup target,TerminalBlockGroup? previous,
        bool remove,CancellationToken token)
    {
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=player || !entityGrids.TryGetValue(target.GridId,out var entry) ||
           entry.Grid.Entity.TryGet<CubeGridGroupsComponent>() is not {} groups) return false;
        var owner=ReadGridOwner(entry.Grid,target.GridId,LocalIdentity());
        if(owner.OwnerId!=player || owner.ViewerId!=player || OwnershipAccess.Grids[target.GridId].CanBuild!=true) return false;
        var group=groups.TryGetGroupById(target.Id);
        if(previous==null ? group!=null :
           group==null || group.ParentGroup!=null || group.SubGroups.Count!=0 ||
           group.Blocks.Count!=target.Blocks.Length || group.DisplayName!=previous.Name ||
           group.ShowInTerminal!=previous.Visible) return false;

        var members=new List<FunctionalBlockComponent>();
        foreach(long id in target.Blocks)
        {
            if(renderBlocks.GetValueOrDefault(id) is not FunctionalBlockComponent block ||
               block.IsDestroyed || block.Grid!=entry.Grid ||
               !(MayUseUnrestricted(id,player) || OwnsBareMagnet(block,player)) ||
               groups.TryGetGroupOfBlock(block.Entity)!=group ||
               members.Any(m=>m.Entity==block.Entity)) return false;
            members.Add(block);
        }
        if(remove)
        {
            groups.RemoveGroup(group!);
            return groups.TryGetGroupById(target.Id)==null &&
                members.All(m=>groups.TryGetGroupOfBlock(m.Entity)==null);
        }
        bool created=group==null;
        group??=new GridGroup {Id=target.Id};
        bool success=false;
        try
        {
            if(created)
            {
                // Keen validates nonempty membership at registration, including on shutdown.
                foreach(var member in members) group.Blocks.Add(member.Entity);
                groups.AddNewGroup(group);
            }
            groups.SetDisplayName(group,target.Name);
            groups.SetShowInTerminal(group,target.Visible);
            success=groups.TryGetGroupById(target.Id)==group && group.DisplayName==target.Name &&
                group.ShowInTerminal==target.Visible && members.All(m=>groups.TryGetGroupOfBlock(m.Entity)==group);
            return success;
        }
        finally
        {
            if(created && !success && groups.TryGetGroupById(target.Id)==group) groups.RemoveGroup(group);
        }
    }
}
