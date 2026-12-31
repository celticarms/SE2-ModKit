using System.Collections.Immutable;

namespace SE2ML;

internal static class GroupBridge
{
    internal static bool Valid(TerminalBlockGroup target) =>
        target.Id!=Guid.Empty && target.GridId>0 && target.Parent==null && !target.HasChildren &&
        !target.Blocks.IsDefaultOrEmpty && target.Blocks.Length<=256 && target.Blocks.All(id=>id>0) &&
        target.Blocks.Distinct().Count()==target.Blocks.Length &&
        !string.IsNullOrWhiteSpace(target.Name) && target.Name.Length<=64 && !target.Name.Any(char.IsControl);

    internal static Func<long,TerminalBlockGroup,TerminalBlockGroup?,bool,CancellationToken,Task<bool>>? Edit;
}

public sealed partial class ModContext
{
    /// <summary>Creates a root group of ungrouped functional blocks. Returns null on refusal.</summary>
    public Task<TerminalBlockGroup?> CreateTerminalGroupAsync(long gridId,string name,IEnumerable<long> blocks,
        bool visible=true,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var ids=blocks.Take(257).Order().ToImmutableArray();
        return ChangeGroup(new(gridId,Guid.NewGuid(),name,ids){Visible=visible},null,token);
    }

    /// <summary>Rename or change visibility if the root group still matches the supplied snapshot.</summary>
    public Task<TerminalBlockGroup?> EditTerminalGroupAsync(TerminalBlockGroup expected,string name,bool visible,
        CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return ChangeGroup(expected with {Name=name,Visible=visible},expected,token);
    }

    /// <summary>Ungroup the members of an unchanged root group without removing any blocks.</summary>
    public async Task<bool> UngroupAsync(TerminalBlockGroup expected,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return await ChangeGroup(expected,expected,token,true).ConfigureAwait(false)!=null;
    }

    private async Task<TerminalBlockGroup?> ChangeGroup(TerminalBlockGroup target,TerminalBlockGroup? previous,CancellationToken token,bool remove=false)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        stop.Token.ThrowIfCancellationRequested();
        if(!GroupBridge.Valid(target) || Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer} || viewer==0 ||
            GetGridOwnership(target.GridId) is not {CanBuild:true} owner || owner.OwnerId!=viewer ||
            owner.ViewerId!=viewer || Volatile.Read(ref GroupBridge.Edit) is not {} run) return null;
        return await run(viewer,target,previous,remove,stop.Token).ConfigureAwait(false) ? target : null;
    }
}
