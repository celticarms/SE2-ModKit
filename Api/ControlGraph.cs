namespace SE2ML;

public sealed record ControlNode(int Id,string Action,int X,int Y,int? Next=null,int? Otherwise=null);

/// <summary>A bounded, acyclic flow graph. No executable code is read from the document.</summary>
public sealed record ControlGraph(int Start,ControlNode[] Nodes)
{
    public void Validate(IEnumerable<string> allowed)
    {
        if(Nodes is not {Length:>=1 and <=64} || Nodes.Any(n=>n==null || n.Id<0 || !allowed.Contains(n.Action)))
            throw new ArgumentException("Expected 1–64 recognized nodes.");
        var map=Nodes.ToDictionary(n=>n.Id);
        var active=new HashSet<int>();
        var seen=new HashSet<int>();
        void Visit(int id){
            if(!map.TryGetValue(id,out var node))throw new ArgumentException("Dangling wire");
            if(!active.Add(id))throw new ArgumentException("Cycle detected");
            if(seen.Add(id)){
                if(node.Next is int yes)Visit(yes);
                if(node.Otherwise is int no)Visit(no);
            }
            active.Remove(id);
        }
        Visit(Start);
        if(seen.Count!=Nodes.Length)throw new ArgumentException("Unreachable node");
    }

    /// <summary>True follows Next, false follows Otherwise. An unwired output returns that result.</summary>
    public async Task<bool> RunAsync(IReadOnlyDictionary<string,Func<CancellationToken,Task<bool>>> handlers,
        CancellationToken token=default)
    {
        var graph=new ControlGraph(Start,Nodes.ToArray());
        var bindings=handlers.ToDictionary(p=>p.Key,p=>p.Value);
        graph.Validate(bindings.Keys);
        var map=graph.Nodes.ToDictionary(n=>n.Id);
        int id=Start;
        while(true){
            token.ThrowIfCancellationRequested();
            var n=map[id];
            bool ok=await bindings[n.Action](token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if((ok?n.Next:n.Otherwise) is not int next)return ok;
            id=next;
        }
    }
}
