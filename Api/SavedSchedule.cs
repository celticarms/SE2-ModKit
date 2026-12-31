using System.Collections.Immutable;

namespace SE2ML;

public sealed record SavedStage(ProductionAddress Machine,Guid Recipe,Guid Product,int BatchLimit);
public sealed record SavedBin(ProductionAddress Block,int Index);
public sealed record SavedSupplier(ProductionAddress Outbound,ProductionAddress Inbound,SavedBin Buffer,
    ImmutableArray<Guid> Imports,ImmutableArray<SavedStage> Stages,float ReserveMW)
{
    public bool AutoDetect { get; init; }
}
public sealed record SavedSchedule(SavedBin Buffer,SavedBin Destination,ImmutableArray<SavedStage> Stages,
    ImmutableArray<ProductionOrder> Orders,float ReserveMW,bool RequirePhysicalPath,SavedSupplier? Supplier,bool Paused)
{
    public ImmutableArray<SavedSupplier> Suppliers { get; init; }=[];

    internal ProductionSchedule? Resolve(BlockInfo[] blocks)
    {
        var names=Suppliers.Select(s=>s.Buffer.Block.Grid).Append(Buffer.Block.Grid).ToHashSet();
        if(Supplier!=null) names.Add(Supplier.Buffer.Block.Grid);
        var sites=new Dictionary<ProductionAddress,BlockInfo?>();
        foreach(var block in blocks)
        {
            if(block.Properties==null || !names.Contains(block.GridName??"") ||
               string.IsNullOrWhiteSpace(block.GridName)) continue;
            var address=ProductionAddress.Capture(block);
            if(!sites.TryAdd(address,block)) sites[address]=null;
        }
        BlockInfo? Find(ProductionAddress a)=>sites.GetValueOrDefault(a);
        ImmutableArray<ProductionStage> Bind(ImmutableArray<SavedStage> stages,long grid)=>
            stages.Select(s=>new ProductionStage(Find(s.Machine) is {} b && b.GridId==grid?b.Id:0,
                s.Recipe,s.Product,s.BatchLimit)).ToImmutableArray();
        if(Find(Buffer.Block) is not {} home || Find(Destination.Block) is not {} output ||
           output.GridId!=home.GridId) return null;
        var local=Bind(Stages,home.GridId);
        if(local.Any(s=>s.MachineId<=0)) return null;
        ProductionSupplier? BindSupplier(SavedSupplier link)
        {
            if(Find(link.Outbound) is not {} a || Find(link.Inbound) is not {} b || Find(link.Buffer.Block) is not {} bin ||
               a.GridId!=bin.GridId || b.GridId!=home.GridId || a.GridId==home.GridId) return null;
            var stages=Bind(link.Stages,a.GridId);
            if(stages.Any(s=>s.MachineId<=0)) return null;
            return new(new(a.Id,b.Id,a.GridId,b.GridId),new(bin.Id,link.Buffer.Index),link.Imports,stages,link.ReserveMW)
                {AutoDetect=link.AutoDetect};
        }
        var remote=Supplier==null?null:BindSupplier(Supplier);
        if(Supplier!=null && remote==null) return null;
        var remotes=Suppliers.Select(BindSupplier).OfType<ProductionSupplier>().ToImmutableArray();
        if(remotes.Length!=Suppliers.Length) return null;
        return new(home.GridId,new(home.Id,Buffer.Index),new(output.Id,Destination.Index),local,Orders,ReserveMW)
            { Supplier=remote,Suppliers=remotes,RequirePhysicalPath=RequirePhysicalPath };
    }
}

public sealed partial class ModContext
{
    private static string ScheduleKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return "schedule:"+name;
    }

    public void SaveSchedule(string name,ProductionSchedule schedule,bool paused=false)
    {
        schedule.Ranked();
        var blocks=GetBlocks().ToArray();
        ProductionAddress Address(long id,long grid)
        {
            var block=blocks.Single(b=>b.Id==id && b.GridId==grid);
            var result=ProductionAddress.Capture(block);
            if(result.Resolve(blocks)!=id) throw new InvalidOperationException("Ambiguous production address.");
            return result;
        }
        SavedBin Bin(InventoryKey key,long grid)=>new(Address(key.BlockId,grid),key.Index);
        ImmutableArray<SavedStage> Save(ImmutableArray<ProductionStage> stages,long grid)=>
            stages.Select(s=>new SavedStage(Address(s.MachineId,grid),s.Recipe,s.Product,s.BatchLimit)).ToImmutableArray();
        var home=schedule.GridId;
        SavedSupplier Capture(ProductionSupplier s)
        {
            var other=s.Dock.LocalGrid;
            return new(Address(s.Dock.LocalBlock,other),Address(s.Dock.RemoteBlock,home),Bin(s.Buffer,other),
                s.Imports,Save(s.Stages,other),s.ReserveMW){AutoDetect=s.AutoDetect};
        }
        Settings.Write(ScheduleKey(name),new SavedSchedule(Bin(schedule.Buffer,home),Bin(schedule.Destination,home),
            Save(schedule.Stages,home),schedule.Orders,schedule.ReserveMW,schedule.RequirePhysicalPath,
            schedule.Supplier==null?null:Capture(schedule.Supplier),paused)
            {Suppliers=schedule.Suppliers.Select(Capture).ToImmutableArray()});
    }

    public SavedSchedule? LoadSchedule(string name)=>Settings.TryRead<SavedSchedule>(ScheduleKey(name),out var data)?data:null;
    public bool RemoveSchedule(string name)=>Settings.Remove(ScheduleKey(name));
    public void PauseSchedule(string name,bool paused)
    {
        var saved=LoadSchedule(name) ?? throw new InvalidOperationException("Schedule not found.");
        Settings.Write(ScheduleKey(name),saved with {Paused=paused});
    }

    /// <summary>Start from StorageReady. Bind once, then refuse a changed grid or replacement machine.</summary>
    public IDisposable ResumeSchedule(string name,TimeSpan interval,Action<ProductionReport> report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if(interval<TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(interval));
        _=LoadSchedule(name) ?? throw new InvalidOperationException("Schedule not found.");
        ProductionSchedule? bound=null;
        long revision=0;
        Dictionary<long,long> revisions=new();
        bool Changed(ProductionSupplier a,ProductionSupplier b)=>a.Dock!=b.Dock || a.Buffer!=b.Buffer ||
            !a.Stages.SequenceEqual(b.Stages) || revisions[a.Dock.LocalGrid]!=Revision(a.Dock.LocalGrid);
        IDisposable? job=null;
        job=Every(interval,async ct=>{
            var saved=LoadSchedule(name);
            if(saved==null){job?.Dispose();return;}
            var plan=saved.Resolve(GetBlocks().ToArray());
            void Hold(string status)=>report(new(plan?.GridId??0,null,saved.ReserveMW,
                saved.Orders.OrderByDescending(o=>o.Priority).Select(o=>new OrderReport(o.Name,o.Priority,0,o.Target,status)).ToImmutableArray()));
            if(bound==null && plan==null){Hold("Unbound");return;}
            if(bound==null)
            {
                bound=plan!;
                revision=Revision(bound.GridId);
                revisions=bound.Sources.ToDictionary(s=>s.Dock.LocalGrid,s=>Revision(s.Dock.LocalGrid));
            }
            if(plan==null || plan.GridId!=bound.GridId || plan.Buffer!=bound.Buffer || plan.Destination!=bound.Destination ||
               !plan.Stages.SequenceEqual(bound.Stages) || plan.Sources.Count()!=bound.Sources.Count() ||
               bound.Sources.Zip(plan.Sources,Changed).Any(changed=>changed) || revision!=Revision(bound.GridId))
            {
                job?.Dispose();
                Hold("TopologyChanged");
                return;
            }
            var result=await RunScheduleAsync(plan,saved.Paused,ct).ConfigureAwait(false);
            if(result.Orders.Any(o=>o.Status=="TopologyChanged")) job?.Dispose();
            report(result);
        });
        return job;
    }
}
