namespace SE2ML;

public sealed partial class ScriptStation
{
    private readonly HashSet<(long Block,int Index)> panels=[];
    internal async Task Display(long id,int index,string text,CancellationToken ct)
    {
        lock(gate)
        {
            ct.ThrowIfCancellationRequested();
            Program.DemandAccess();
            if(!panels.Contains((id,index)))
            {
                if(panels.Count>=8 || api.GetTextSurface(id,index) is not {ClaimedByThisMod:false} ||
                   !api.TryClaimTextSurface(id,index))throw new InvalidOperationException("LCD must be empty and unreserved.");
                panels.Add((id,index));
            }
            var snapshot=api.GetTextSurface(id,index);
            if(snapshot is not {ClaimedByThisMod:true,Pending:false} ||
               !api.TrySetTextSurface(snapshot,snapshot.Settings with {Text=text,ShowText=true}))
                throw new InvalidOperationException("LCD changed or no longer claimed.");
        }
        await ScriptWorld.WaitUntil(()=>api.GetTextSurface(id,index) is
            {ClaimedByThisMod:true,Pending:false,Settings.ShowText:true} live && live.Settings.Text==text,ct);
    }
}
