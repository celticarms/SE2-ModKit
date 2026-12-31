namespace SE2ML;

public sealed record SavedUpgrade(ProductionAddress Machine,ProductionAddress? Mount,ProductionUpgrade Module,
    float OriginalSpeed,decimal OriginalYield);

public sealed partial class ModContext
{
    internal static bool Touches(CellBounds a,CellBounds b)
    {
        static int Check(int min,int max,int low,int high)=>
            (long)max+1==low || (long)high+1==min ? 1 : max<low || high<min ? 2 : 0;
        return Check(a.Min.X,a.Max.X,b.Min.X,b.Max.X)+Check(a.Min.Y,a.Max.Y,b.Min.Y,b.Max.Y)+
            Check(a.Min.Z,a.Max.Z,b.Min.Z,b.Max.Z)==1;
    }

    /// <summary>Use one distinct powered block touching the machine as the physical module.</summary>
    public Task<bool> MountUpgradeAsync(long machine,long mount,ProductionUpgrade module,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(module);
        module.Validate();
        if(machine==mount || mount<=0)return Task.FromResult(false);
        return ChangeUpgrade(machine,module.Slot,module,token,mount);
    }

    private static string UpgradeKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return "upgrade:"+name;
    }

    public void SaveUpgrade(string name,long machine,UpgradeSlot slot)
    {
        var installed=GetProductionUpgrades(machine).Single(i=>i.Owner==Id && i.Module.Slot==slot);
        var blocks=GetBlocks();
        ProductionAddress Address(long id)
        {
            var address=ProductionAddress.Capture(blocks.Single(b=>b.Id==id));
            if(address.Resolve(blocks)!=id)throw new InvalidOperationException("Ambiguous upgrade address.");
            return address;
        }
        Settings.Write(UpgradeKey(name),new SavedUpgrade(Address(machine),installed.MountId is long id?Address(id):null,
            installed.Module,installed.OriginalSpeed,installed.OriginalYield));
    }

    public SavedUpgrade? LoadUpgrade(string name)=>Settings.TryRead<SavedUpgrade>(UpgradeKey(name),out var item)?item:null;
    public bool ForgetUpgrade(string name)=>Settings.Remove(UpgradeKey(name));

    /// <summary>Call after StorageReady and device indexing. Missing and ambiguous bindings fail closed.</summary>
    public Task<bool> RestoreUpgradeAsync(string name,CancellationToken token=default)
    {
        var saved=LoadUpgrade(name);
        if(saved?.Machine==null || saved.Module==null)return Task.FromResult(false);
        var blocks=GetBlocks();
        var mount=saved.Mount?.Resolve(blocks);
        if(saved.Machine.Resolve(blocks) is not long machine || saved.Mount!=null && mount==null)
            return Task.FromResult(false);
        try { saved.Module.Validate(); } catch(ArgumentOutOfRangeException){return Task.FromResult(false);}
        return ChangeUpgrade(machine,saved.Module.Slot,saved.Module,token,mount,saved);
    }
}
