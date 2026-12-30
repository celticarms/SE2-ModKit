namespace SE2ML;

public sealed partial class ModContext
{
    // The original token flows to nested jobs, even when an old worker outlives its world.
    private readonly AsyncLocal<CancellationToken?> workerWorld=new();
    private readonly object backgroundGate=new();
    private ClientQueue? callbacks;

    /// <summary>Cancellation for this worker's original world, or the current world on the client.</summary>
    public CancellationToken JobStopping => workerWorld.Value ?? WorldStopping;

    /// <summary>Run one cooperative worker. The returned task represents the work only.
    /// Completion runs on a later client update after success or failure, never after world cancellation.</summary>
    public Task RunBackground(Action<CancellationToken> work,Action? completed=null)
    {
        ArgumentNullException.ThrowIfNull(work);
        var token=JobStopping;
        token.ThrowIfCancellationRequested();
        var queue=completed==null ? null : ClientCallbacks(token);
        var job=Task.Run(()=>
        {
            workerWorld.Value=token;
            token.ThrowIfCancellationRequested();
            work(token);
            token.ThrowIfCancellationRequested();
        },token);
        _=job.ContinueWith(done=>
        {
            if(done.Exception is { } failure) Log($"Background job failed: {failure.GetBaseException()}");
            if(completed!=null && !done.IsCanceled) queue!.Add(completed,-1,1);
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return job;
    }

    /// <summary>Enqueue an action on the owning client's update. Subsequent calls run once per
    /// frame until count is reached. Pending actions expire on world unload or mod stop.</summary>
    public void PostToClient(Action action,long startFrame=-1,int count=1)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfLessThan(count,1);
        ClientCallbacks(JobStopping).Add(action,startFrame,count);
    }

    private ClientQueue ClientCallbacks(CancellationToken token)
    {
        lock(backgroundGate)
        {
            token.ThrowIfCancellationRequested();
            if(token!=WorldStopping) throw new OperationCanceledException(token);
            if(callbacks?.World==token) return callbacks;
            var queue=new ClientQueue(this,token);
            var subscription=OnClientFrame(queue.Pump);
            if(token!=WorldStopping || token.IsCancellationRequested)
            {
                subscription.Dispose();
                throw new OperationCanceledException(token);
            }
            token.UnsafeRegister(static value=>((ClientQueue)value!).Clear(),queue);
            return callbacks=queue;
        }
    }

    private sealed class ClientQueue(ModContext owner,CancellationToken token)
    {
        internal CancellationToken World => token;
        private readonly Queue<(Action Action,long Start,int Count)> pending=[];
        internal void Clear() { lock(pending) pending.Clear(); }
        internal void Add(Action action,long start,int count)
        {
            lock(pending)
                if(!token.IsCancellationRequested) pending.Enqueue((action,start,count));
        }

        internal void Pump(ClientFrame frame)
        {
            // A callback can post again. Only drain work present at the start of this update.
            int remaining;
            lock(pending) remaining=pending.Count;
            while(remaining-- > 0)
            {
                (Action Action,long Start,int Count) item;
                lock(pending)
                    if(!pending.TryDequeue(out item)) return;
                if(token.IsCancellationRequested || owner.WorldStopping!=token) return;
                if(frame.Number<item.Start) { Add(item.Action,item.Start,item.Count); continue; }
                try
                {
                    item.Action();
                    if(item.Count>1) Add(item.Action,item.Start,item.Count-1);
                }
                catch(Exception ex) { owner.Log($"Client callback failed: {ex}"); }
            }
        }
    }
}
