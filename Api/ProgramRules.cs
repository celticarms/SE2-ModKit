namespace SE2ML;

/// <summary>Use an immutable JSON value. Set commits to the current block location before publishing the new value.</summary>
public sealed class ComponentState<T>
{

    private readonly EntityStorage store;
    private readonly Guid key;
    private readonly T initial;
    internal ComponentState(EntityStorage store,string name,T initial)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        this.store=store;
        this.initial=initial;
        key=new Guid(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("SE2ML.Component/"+name)).AsSpan(0,16));
    }
    public bool IsPersistent=>store.IsPersistent;
    public T Value=>store.TryGetValue(key,out var text) ?
        System.Text.Json.JsonSerializer.Deserialize<T>(text!)! : initial;
    public void Set(T next)
    {
        var text=System.Text.Json.JsonSerializer.Serialize(next);
        if(!store.TryGetValue(key,out var current) || current!=text) store.SetValue(key,text);
    }
}
public sealed partial class Block
{
    public ComponentState<T> State<T>(string name,T initial)
    {
        world.ThrowIfCancellationRequested();
        return new(context.GetEntityStorage(Id)??throw new InvalidOperationException("No entity storage."),name,initial);
    }
}

public sealed partial class ModContext
{
    public IDisposable RegisterPersistentComponent<T>(string name,Func<BlockInfo,bool> matches,
        Func<Block,T> initial,Func<Block,ComponentState<T>,IBlockComponent> create,int everyFrames=10)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(create);
        return RegisterBlockComponent(matches,b=>create(b,b.State(name,initial(b))),everyFrames);
    }

    /// <summary>Sample a predicate on client frames. Run once on each rising edge, with no overlapping work.</summary>
    public IDisposable When(Func<ClientFrame,bool> condition,Func<CancellationToken,Task> action,int everyFrames=1)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(everyFrames);
        var rule=new ProgramRule(this,condition,action,everyFrames);
        rule.Start();
        return rule;
    }

    private sealed class ProgramRule(ModContext owner,Func<ClientFrame,bool> test,Func<CancellationToken,Task> action,int period):IDisposable
    {
        private readonly CancellationTokenSource stop=CancellationTokenSource.CreateLinkedTokenSource(owner.JobStopping);
        private IDisposable? frames;
        private bool previous;
        private int remaining,busy,closed;
        internal void Start()
        {
            remaining=period;
            stop.Token.ThrowIfCancellationRequested();
            frames=owner.OnClientFrame(frame=>
            {
                if(--remaining!=0 || stop.IsCancellationRequested) return;
                remaining=period;
                bool current=test(frame);
                bool run=current && !previous;
                previous=current;
                if(run && Interlocked.CompareExchange(ref busy,1,0)==0) _=Execute(stop.Token);
            });
        }
        private async Task Execute(CancellationToken token)
        {
            try { await action(token).ConfigureAwait(false); }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { }
            catch(Exception e) { owner.Log("Automation stopped: "+e.Message); Dispose(); }
            finally { Volatile.Write(ref busy,0); }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref closed,1)!=0) return;
            frames?.Dispose();
            try { stop.Cancel(); } finally { stop.Dispose(); }
        }
    }
}
