namespace SE2ML;

public enum ModuleAction { Remove,Install,Replace }
public sealed record ModuleResult(string Status,decimal? RemovedFill,decimal? InstalledFill);
internal sealed record ModuleEdit(long Id,int Slot,InventoryKey Cargo,ModuleAction Action,InventoryItemSnapshot? Spare,bool Preview);
internal static class ModuleAccess
{
    internal static Func<ModuleEdit,long,CancellationToken,Task<ModuleResult>>? Edit;
}
public sealed partial class Block
{
    /// <summary>Service a zero-based battery inventory from editable cargo on the same owned local grid.</summary>
    public async Task<ModuleResult> ServiceModuleAsync(int slot,InventoryKey cargo,ModuleAction action,
        InventoryItemSnapshot? spare=null,bool preview=true,CancellationToken token=default)
    {
        if(slot<0 || cargo.BlockId==Id || cargo.BlockId<=0 || !Enum.IsDefined(action) ||
           (action==ModuleAction.Remove ? spare!=null : spare is not {Amount:1,ContainerFillRatio:>=0 and <=1}))
            throw new ArgumentException("Choose a battery slot, separate cargo and one sampled spare for installation or replacement.");
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        active.Token.ThrowIfCancellationRequested();
        if(!Exists || context.GetDevice(Id)?.Battery==null ||
           context.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player} ||
           context.GetBlock(cargo.BlockId) is not {} source ||
           context.Specializations.GetValueOrDefault(source.DefinitionId) is not CargoSpec ||
           Volatile.Read(ref ModuleAccess.Edit) is not {} edit)throw new InvalidOperationException("Local battery and cargo required.");
        return await edit(new(Id,slot,cargo,action,spare,preview),player,active.Token).ConfigureAwait(false);
    }
}
