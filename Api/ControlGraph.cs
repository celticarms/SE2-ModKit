namespace SE2ML;

public sealed record ControlNode(int Id,string Action,int X,int Y,int? Next=null,int? Otherwise=null)
{
    public string Argument {get;init;}="";
}

public sealed class NodeLibrary
{
    internal readonly Dictionary<string,Func<ControlNode,CancellationToken,Task<bool>>> Handlers=new(StringComparer.Ordinal);
    public void Register(string name,Func<ControlNode,CancellationToken,Task<bool>> handler)
    {
        if(!ValidName(name))throw new ArgumentException("Expected an action ID of 1–48 letters, digits, dots, underscores or hyphens.");
        Handlers.Add(name,handler??throw new ArgumentNullException(nameof(handler)));
    }
    public static bool ValidName(string name)=>!string.IsNullOrEmpty(name) && name.Length<=48 &&
        name.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-');
}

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
        var library=new NodeLibrary();
        foreach(var pair in handlers)library.Handlers.Add(pair.Key,(_,ct)=>pair.Value(ct));
        return await RunNodesAsync(library,token).ConfigureAwait(false);
    }

    /// <summary>Only handlers explicitly bound by the current mod can run.</summary>
    public async Task<bool> RunNodesAsync(NodeLibrary library,CancellationToken token=default)
    {
        var graph=new ControlGraph(Start,Nodes.ToArray());
        var bindings=library.Handlers.ToDictionary(p=>p.Key,p=>p.Value);
        graph.Validate(bindings.Keys);
        var map=graph.Nodes.ToDictionary(n=>n.Id);
        int id=Start;
        while(true){
            token.ThrowIfCancellationRequested();
            var n=map[id];
            bool ok=await bindings[n.Action](n,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if((ok?n.Next:n.Otherwise) is not int next)return ok;
            id=next;
        }
    }
}
