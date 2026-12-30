using System.Collections.Immutable;

namespace SE2ML;

public sealed record GridAssembly(long Root,GridLinkKind Kind,long Version,ImmutableArray<GridInfo> Grids,
    ImmutableArray<ConnectionInfo> Endpoints)
{
    public IEnumerable<GridInfo> Subgrids => Grids.Where(g=>g.Id!=Root);
}

public sealed record DemandAllocation(long BlockId,float Requested,float Assigned,bool Applied);
public sealed record ResourcePlan(long GridId,string Resource,float Budget,bool Preview,ImmutableArray<DemandAllocation> Allocations)
{
    public float Assigned => Allocations.Sum(a=>a.Assigned);
}

public sealed partial class ModContext
{
    public GridAssembly? AssemblyOf(long gridId,GridLinkKind kind=GridLinkKind.Mechanical)
    {
        var graph=ConnectionAccess.Current;
        if(JobStopping.IsCancellationRequested || GetGrid(gridId)==null) return null;
        var ids=graph.Group(gridId,kind);
        if(ids.IsEmpty) ids=[gridId];
        return new(gridId,kind,graph.Version,ids.Select(GetGrid).OfType<GridInfo>().ToImmutableArray(),
            graph.Devices.Values.Where(c=>ids.Contains(c.GridId)).OrderBy(c=>c.BlockId).ToImmutableArray());
    }

    public IDisposable WatchAssembly(long gridId,Action<GridAssembly?> changed,GridLinkKind kind=GridLinkKind.Mechanical)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var last=AssemblyOf(gridId);
        return OnClientFrame(_=>
        {
            if(last?.Version==GridConnectionVersion && GetGrid(gridId)!=null) return;
            var current=AssemblyOf(gridId,kind);
            bool same=last==null ? current==null : current!=null &&
                last.Grids.Select(g=>g.Id).SequenceEqual(current.Grids.Select(g=>g.Id)) &&
                last.Endpoints.SequenceEqual(current.Endpoints);
            last=current;
            if(!same) changed(current);
        });
    }

    public async Task<bool> CommandEndpointAsync(GridAssembly expected,long blockId,ConnectionCommand command,
        CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var endpoint=expected.Endpoints.FirstOrDefault(c=>c.BlockId==blockId);
        if(endpoint==null || AssemblyOf(expected.Root,expected.Kind) is not {} live ||
            !live.Endpoints.Contains(endpoint) || !CanRequestConnection(blockId,command)) return false;
        return await RequestConnectionAsync(blockId,command,token).ConfigureAwait(false);
    }

    /// <summary>Allocate a demand ceiling in caller priority order. No write unless preview is false.</summary>
    public async Task<ResourcePlan> DistributeAsync(long gridId,string resource,float budget,
        IEnumerable<long> priority,bool preview=true,CancellationToken token=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentNullException.ThrowIfNull(priority);
        if(!float.IsFinite(budget) || budget<0) throw new ArgumentOutOfRangeException(nameof(budget));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,JobStopping);
        linked.Token.ThrowIfCancellationRequested();
        var ids=priority.Take(129).ToArray();
        if(ids.Length is 0 or >128 || ids.Distinct().Count()!=ids.Length) throw new ArgumentException("Choose 1–128 distinct sinks.");
        var rows=ImmutableArray.CreateBuilder<DemandAllocation>();
        bool InScope(long id)=>GetBlock(id) is {} block && (block.GridId==gridId ||
            resource=="Electricity" && GetGridGroup(gridId,GridLinkKind.Electrical).Contains(block.GridId));
        float left=budget;
        foreach(var id in ids)
        {
            if(!InScope(id) || GetResourceInputs(id).FirstOrDefault(r=>r.Resource==resource) is not {} input ||
                !float.IsFinite(input.Required) || !float.IsFinite(input.Capacity) || input.Required<0 || input.Capacity<0)
                throw new ArgumentException($"Missing or invalid {resource} input on #{id}");
            float assigned=Math.Min(left,Math.Min(input.Required,input.Capacity));
            rows.Add(new(id,input.Required,assigned,false));
            left-=assigned;
        }
        if(!preview)
        {
            foreach(var row in rows)
                if(row.Requested!=row.Assigned && Block(row.BlockId)?.CanEditProperties!=true)
                    throw new InvalidOperationException($"Cannot edit #{row.BlockId}");
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                if(row.Assigned==row.Requested) continue;
                if(!InScope(row.BlockId) || !GetResourceInputs(row.BlockId).Any(r=>r.Resource==resource && r.Required==row.Requested) ||
                    !await SetResourceDemandAsync(row.BlockId,resource,row.Assigned,linked.Token).ConfigureAwait(false)) break;
                rows[i]=row with { Applied=true };
            }
        }
        return new(gridId,resource,budget,preview,rows.ToImmutable());
    }
}
