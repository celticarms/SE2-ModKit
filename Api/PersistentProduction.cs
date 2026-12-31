using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Stable address within one saved world. Runtime IDs are resolved only from unique matches.</summary>
public sealed record ProductionAddress(string Grid,GridCell Cell,Guid Definition)
{
    internal static ProductionAddress Capture(BlockInfo block) =>
        !string.IsNullOrWhiteSpace(block.GridName) && block.Properties is {} p
            ? new(block.GridName,p.Min,block.DefinitionId)
            : throw new InvalidOperationException("Use a named grid and a placed block.");

    internal long? Resolve(IEnumerable<BlockInfo> blocks)
    {
        var matches=blocks.Where(b=>b.GridName==Grid && b.Properties?.Min==Cell && b.DefinitionId==Definition)
            .Take(2).ToArray();
        return matches.Length==1 ? matches[0].Id : null;
    }
}

public sealed record ProductionProfile(ImmutableArray<ProductionAddress> Machines,ProductionAddress Supply,
    int SupplySlot,ProductionAddress Destination,int DestinationSlot,StockTarget Target,bool RequirePhysicalPath);

public sealed partial class ModContext
{
    private static string ProfileKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return "production:"+name;
    }

    public void SaveProductionProfile(string name,StockRule rule,IEnumerable<long> machineIds)
    {
        var blocks=GetBlocks();
        ProductionAddress Locate(long id)
        {
            var block=blocks.Single(b=>b.Id==id && b.GridId==rule.GridId);
            var address=ProductionAddress.Capture(block);
            if(address.Resolve(blocks)!=id) throw new InvalidOperationException("Ambiguous production address.");
            return address;
        }
        var ids=machineIds.Take(33).ToArray();
        if(ids.Length is <1 or >32 || ids.Distinct().Count()!=ids.Length ||
            ids.Contains(rule.Supply.BlockId) || ids.Contains(rule.Destination.BlockId) ||
            rule.Supply.Index<0 || rule.Destination.Index<0 ||
            ids.Any(id=>GetMachineRecipes(id)?.Recipes.Contains(rule.Target.Recipe)!=true) ||
            !RecipeCatalog.Recipes.TryGetValue(rule.Target.Recipe,out var recipe))
            throw new ArgumentException("Invalid fleet or recipe.");
        rule.Target.Plan(0,recipe.Outputs.Where(o=>o.Item==rule.Target.Item).Sum(o=>o.Amount));
        Settings.Write(ProfileKey(name),new ProductionProfile(ids.Select(Locate).ToImmutableArray(),
            Locate(rule.Supply.BlockId),rule.Supply.Index,Locate(rule.Destination.BlockId),rule.Destination.Index,
            rule.Target,rule.RequirePhysicalPath));
    }

    public ProductionProfile? LoadProductionProfile(string name) =>
        Settings.TryRead<ProductionProfile>(ProfileKey(name),out var profile)?profile:null;

    public bool RemoveProductionProfile(string name) => Settings.Remove(ProfileKey(name));

    /// <summary>Start once from StorageReady. Wait for streaming and stop on changed or ambiguous bindings.</summary>
    public IDisposable ResumeProduction(string name,TimeSpan interval,Action<FleetReport>? report=null)
    {
        if(interval<TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(interval));
        var profile=LoadProductionProfile(name) ?? throw new InvalidOperationException("No saved production profile.");
        var lifetime=JobStopping;
        lifetime.ThrowIfCancellationRequested();
        long[]? bound=null;
        long revision=0,grid=0;
        IDisposable? job=null;
        job=Every(interval,async token=>
        {
            lifetime.ThrowIfCancellationRequested();
            var blocks=GetBlocks();
            var found=profile.Machines.Append(profile.Supply).Append(profile.Destination)
                .Select(a=>a.Resolve(blocks)).ToArray();
            var ids=found.Select(i=>i.GetValueOrDefault()).ToArray();
            var grids=blocks.Where(b=>ids.Contains(b.Id)).Select(b=>b.GridId).Distinct().ToArray();
            if(found.Any(i=>!i.HasValue) || grids.Length!=1 ||
                bound!=null && (!ids.SequenceEqual(bound) || grids[0]!=grid || revision!=Revision(grid)))
            {
                if(bound!=null) job?.Dispose();
                report?.Invoke(new(bound==null?"WaitingForBindings":"TopologyChanged",0,0,[]));
                return;
            }
            if(bound==null)
            {
                bound=ids;
                grid=grids[0];
                revision=Revision(grid);
            }
            var rule=new StockRule(grid,new(ids[^2],profile.SupplySlot),new(ids[^1],profile.DestinationSlot),
                profile.Target){RequirePhysicalPath=profile.RequirePhysicalPath};
            var result=await BalanceStockAsync(rule,ids[..^2],false,token).ConfigureAwait(false);
            if(result.Status=="TopologyChanged") job?.Dispose();
            report?.Invoke(result);
        });
        return job;
    }
}
