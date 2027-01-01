namespace SE2ML;

/// <summary>Script parameters use n (number), s (string) and b (boolean). A null result is an action.</summary>
public sealed record ScriptSignature(string Name, string Parameters, char? Result = null);

public sealed partial class ModContext
{
    /// <summary>Make this context available to installed script libraries for the current world.</summary>
    public IDisposable OpenScriptHost() => ScriptLibraries.Open(this);

    /// <summary>Register a library for opted-in hosts. Dispose on unload. Deferred commands cancel with the provider.</summary>
    public IDisposable RegisterScriptLibrary(IEnumerable<ScriptSignature> signatures, Func<ScriptCall, object> invoke,
        Func<ModContext, IDisposable>? attach = null) => ScriptLibraries.Add(this, signatures.ToArray(), invoke, attach);

    public bool TryGetScriptStation(long panel, out ScriptStation? station) => Stations.TryGetValue(panel,out station);
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<long,ScriptStation> Stations = new();
}

internal static class ScriptLibraries
{
    internal sealed class Library(ModContext owner,Func<ScriptCall,object> invoke,Func<ModContext,IDisposable>? attach)
    {
        internal readonly Func<ScriptCall,object> Invoke = invoke;
        internal readonly Func<ModContext,IDisposable>? Attach = attach;
        internal readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(owner.Stopping);
    }
    private sealed class Handle(Action release) : IDisposable
    {
        private Action? cleanup = release;
        public void Dispose() => Interlocked.Exchange(ref cleanup,null)?.Invoke();
    }
    private static readonly Dictionary<string,(Library Provider,ScriptSignature Spec)> commands = new();
    private static readonly Dictionary<ModContext,Dictionary<Library,IDisposable?>> hosts = new();

    internal static IDisposable Add(ModContext owner,ScriptSignature[] definitions,Func<ScriptCall,object> invoke,Func<ModContext,IDisposable>? attach)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        lock (commands)
        {
            if (definitions.Length == 0 || definitions.Select(s=>s.Name).Distinct().Count()!=definitions.Length ||
                definitions.Any(s=>string.IsNullOrEmpty(s.Name) || !char.IsAsciiLetter(s.Name[0]) ||
                !s.Name.All(char.IsAsciiLetterOrDigit) || s.Parameters.Any(c=>!"nsb".Contains(c)) ||
                s.Result is char kind && !"nsb".Contains(kind) || commands.ContainsKey(s.Name) || BlockScript.BuiltIn(s.Name)))
                throw new ArgumentException("Invalid or duplicate script command.");
            var lib = new Library(owner,invoke,attach);
            var registration = new Handle(() =>
            {
                lock(commands)
                {
                    foreach(var s in definitions) commands.Remove(s.Name);
                    lib.Stop.Cancel();
                    foreach(var map in hosts.Values)
                        if(map.Remove(lib,out var service)) service?.Dispose();
                    lib.Stop.Dispose();
                }
            });
            try
            {
                foreach(var s in definitions) commands.Add(s.Name,(lib,s));
                foreach(var (host,map) in hosts) map.Add(lib,attach?.Invoke(host));
                return registration;
            }
            catch { registration.Dispose(); throw; }
        }
    }

    internal static IDisposable Open(ModContext host)
    {
        lock(commands)
        {
            var map = new Dictionary<Library,IDisposable?>();
            hosts.Add(host,map);
            var handle = new Handle(() =>
            {
                lock(commands)
                {
                    hosts.Remove(host);
                    foreach(var service in map.Values) service?.Dispose();
                }
            });
            try
            {
                foreach(var lib in commands.Values.Select(v=>v.Provider).Distinct())
                    map.Add(lib,lib.Attach?.Invoke(host));
                return handle;
            }
            catch { handle.Dispose(); throw; }
        }
    }

    internal static ScriptSignature? Lookup(string name)
    {
        lock(commands) return commands.GetValueOrDefault(name).Spec;
    }

    internal static bool Resolve(ModContext host,ScriptSignature expected,out Library? provider)
    {
        lock(commands)
        {
            var entry = commands.GetValueOrDefault(expected.Name);
            if(entry.Spec != expected) throw new InvalidOperationException($"Script command {expected.Name} changed or was unloaded. Recompile the script.");
            provider = entry.Provider;
            return provider != null && hosts.TryGetValue(host,out var map) && map.ContainsKey(provider);
        }
    }
}

public sealed class ScriptCall
{
    internal ScriptWorld World { get; }
    public string Name { get; }
    public object[] Arguments { get; }
    private readonly Func<Func<CancellationToken,Task>,object> enqueue;
    private readonly CancellationToken lifetime;

    internal ScriptCall(ScriptWorld world,string name,object[] args,Func<Func<CancellationToken,Task>,object> defer,CancellationToken token)
    {
        World=world; Name=name; Arguments=args; enqueue=defer; lifetime=token;
    }
    public object Defer(Func<CancellationToken,Task> command) => enqueue(async ct =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime);
        stop.Token.ThrowIfCancellationRequested();
        World.Check();
        await command(stop.Token);
    });
    public ModContext Api => World.Context;
    public long Grid => World.GridId;
    public Block Target(long id) => World.Target(id);
    public long Integer(int i,long min=0,long max=int.MaxValue) =>
        Arguments[i] is double n && n>=min && n<=max && n==Math.Truncate(n) ? (long)n :
            throw new ArgumentException("Expected an integer in range.");
    public long Id(int i) => Integer(i,1,9007199254740991);
}

/// <summary>Checked operations shared by extension commands on one script invocation.</summary>
public abstract class ScriptActions(ScriptCall call)
{
    protected ScriptCall Call=>call;
    protected Task Survey(long id,double radius,CancellationToken ct)=>call.World.Survey(id,radius,ct);
    protected Task Prospect(long id,double radius,CancellationToken ct)=>call.World.Prospect(id,radius,ct);
    protected ModContext api => call.Api;
    protected long grid => call.Grid;
    protected BlockProgram host => call.World.Program;
    protected ScriptStation? station => call.World.Station;
    protected ScriptStation LiveStation => station ?? throw new InvalidOperationException("Use a live station.");
    protected int priority { get=>call.World.Priority; set=>call.World.Priority=value; }
    protected bool BeginFlight()=>ScriptWorld.flying.TryAdd(grid,0);
    protected void EndFlight()=>ScriptWorld.flying.TryRemove(grid,out _);
    protected void Check() => call.World.Check();
    protected Block Target(long id)=>call.Target(id);
    protected WorldPoint Location(long id)=>call.World.Location(id);
    protected Guid Definition(string key,bool recipe)=>call.World.Definition(key,recipe);
    protected FreightAddress Address(long id)=>call.World.Address(id);
    protected long Locate(FreightAddress address)=>call.World.Locate(address);
    protected void CheckReserve()=>call.World.CheckReserve();
    protected static Task WaitUntil(Func<bool> ready,CancellationToken ct)=>ScriptWorld.WaitUntil(ready,ct);
    protected Task Flight(long pilot, WorldPoint point,double speed,CancellationToken ct,bool cruise=false,bool surface=false)
        => call.World.Flight(pilot,point,speed,ct,cruise:cruise,surface:surface);
    protected Task Depart(long pilot,long port,ConnectorPair pair,GridInfo ship,CancellationToken ct)=>call.World.Depart(pilot,port,pair,ship,ct);
    protected Task Service(long port,long id,double target,int seconds,CancellationToken ct,long supply)=>call.World.Service(port,id,target,seconds,ct,supply);
    protected Task FreightRun(long pilot,double speed,CancellationToken ct,FreightPlan plan,Action<FreightPlan> save)=>call.World.FreightRun(pilot,speed,ct,plan,save);
    protected Task Deliver(long pilot,long port,long peer,InventoryKey from,InventoryKey to,Guid item,decimal amount,CancellationToken ct,bool dockedOnly)
        =>call.World.Deliver(pilot,port,peer,from,to,item,amount,ct,dockedOnly:dockedOnly);
}

internal sealed partial class ScriptWorld
{
    internal ModContext Context => api;
    internal BlockProgram Program => host;
    internal long GridId => grid;
    internal ScriptStation? Station => station;
    internal int Priority {get=>priority;set=>priority=value;}
}
