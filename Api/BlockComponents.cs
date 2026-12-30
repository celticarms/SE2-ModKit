using System.Collections.Concurrent;

namespace SE2ML;

public interface IBlockComponent : IDisposable
{
    void Update(ClientFrame frame);
}

public sealed partial class ModContext
{
    /// <summary>One instance per matching placement. Factories and updates run on client frames.</summary>
    public IDisposable RegisterBlockComponent(Func<BlockInfo,bool> matches,Func<Block,IBlockComponent> create,int everyFrames=10)
    {
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(everyFrames);
        var lifetime=JobStopping;
        lifetime.ThrowIfCancellationRequested();
        var pending=new ConcurrentQueue<long>();
        var active=new Dictionary<long,IBlockComponent>();
        var gate=new object();
        bool closed=false;
        int remaining=everyFrames;
        void Enqueue(BlockInfo info)=>pending.Enqueue(info.Id);
        void Remove(long id)
        {
            if(!active.Remove(id,out var component)) return;
            try { component.Dispose(); } catch(Exception ex) { Log($"Component #{id} disposal failed: {ex.Message}"); }
        }
        BlockAdded+=Enqueue;
        BlockRemoved+=Enqueue;
        foreach(var item in GetBlocks()) Enqueue(item);
        var frames=OnClientFrame(frame=>
        {
            lock(gate)
            {
                if(closed) return;
                // Bound placement work per frame when loading large blueprints.
                for(int budget=4096;!closed && budget>0 && pending.TryDequeue(out var id);budget--)
                {
                    if(GetBlock(id) is not {} info) { Remove(id); continue; }
                    if(active.ContainsKey(id)) continue;
                    try
                    {
                        if(!matches(info) || closed) continue;
                        var component=create(new Block(this,info))??throw new InvalidOperationException("Null component");
                        if(closed) component.Dispose();
                        else active.Add(id,component);
                    }
                    catch(Exception ex) { Log($"Component #{id} failed to load: {ex.Message}"); }
                }
                if(--remaining!=0) return;
                remaining=everyFrames;
                foreach(var (id,component) in active.ToArray())
                {
                    if(closed) break;
                    try { component.Update(frame); }
                    catch(Exception ex) { Remove(id); Log($"Component #{id} stopped: {ex.Message}"); }
                }
            }
        });
        void Close()
        {
            lock(gate)
            {
                if(closed) return;
                closed=true;
                BlockAdded-=Enqueue;
                BlockRemoved-=Enqueue;
                frames.Dispose();
                foreach(var id in active.Keys.ToArray()) Remove(id);
                pending.Clear();
            }
        }
        var cleanup=lifetime.Register(Close);
        return new ComponentLease(()=> { cleanup.Unregister(); Close(); });
    }

    private sealed class ComponentLease(Action release):IDisposable
    {
        private Action? close=release;
        public void Dispose()=>Interlocked.Exchange(ref close,null)?.Invoke();
    }
}
