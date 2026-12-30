using System.Collections.Immutable;

namespace SE2ML;

[Flags]
public enum BlockChanges { None=0, Device=1, Queue=2, Connections=4, Removed=8, Access=16 }
public sealed record BlockSample(DeviceInfo? Device,ImmutableArray<MachineQueueEntry> Queue,
    ImmutableArray<(InventoryKey Source,InventoryKey Destination)> Connections,BlockOwnership? Access);
public sealed record BlockUpdate(long BlockId,long Frame,BlockChanges Changes,BlockSample Before,BlockSample? After);

public sealed partial class Block
{
    public BlockSample Sample()
    {
        if(!Exists) throw new InvalidOperationException("Block unavailable.");
        var links=context.GetInventories(Id).SelectMany(i=>i.Connected.Select(other=>(i.Key,other)))
            .OrderBy(p=>p.Key.Index).ThenBy(p=>p.other.BlockId).ThenBy(p=>p.other.Index).ToImmutableArray();
        return new(context.GetDevice(Id),context.GetMachineRecipes(Id)?.State?.Queue??[],links,context.GetBlockOwnership(Id));
    }

    public IDisposable Watch(Action<BlockUpdate> changed,int everyFrames=10)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(everyFrames);
        var previous=Sample();
        int remaining=everyFrames;
        IDisposable? registration=null;
        registration=context.OnClientFrame(frame=>
        {
            if(--remaining>0) return;
            remaining=everyFrames;
            if(!Exists)
            {
                registration?.Dispose();
                changed(new(Id,frame.Number,BlockChanges.Removed,previous,null));
                return;
            }
            var next=Sample();
            var flags=BlockChanges.None;
            if(previous.Device!=next.Device) flags|=BlockChanges.Device;
            if(previous.Access!=next.Access) flags|=BlockChanges.Access;
            if(!previous.Queue.SequenceEqual(next.Queue)) flags|=BlockChanges.Queue;
            if(!previous.Connections.SequenceEqual(next.Connections)) flags|=BlockChanges.Connections;
            if(flags==BlockChanges.None) return;
            var before=previous;
            previous=next;
            changed(new(Id,frame.Number,flags,before,next));
        });
        return registration;
    }
}

public sealed partial class ModContext
{
    /// <summary>Register one read-only F8 command for this mod. Enable in development builds.</summary>
    public IDisposable? RegisterDebugger(string command)
    {
        var gate=new object();
        var history=new Queue<string>();
        IDisposable? watch=null;
        HudWindow? explorer=null;
        var registration=this.RegisterCommand(command,"status | content <name> | explorer | grid <id> | inspect/queue/watch <block ID> | routes | events | stop",
            async (args,token)=>
        {
            token.ThrowIfCancellationRequested();
            if(World==null) return "Load a world first";
            if(args is [] or ["status"])
                return $"{Id} API {ScriptingApi.Version} | {Session?.Role} | {GetBlocks().Count()} blocks | {RecipeCatalog.Recipes.Count} recipes";
            if(args is ["content",var name])
            {
                bool Match(string label)=>label.Contains(name,StringComparison.OrdinalIgnoreCase);
                var results=BlockDefinitions.Values.Where(b=>Match(b.DisplayName)||Match(b.Subtype))
                    .Select(b=>$"Block {b.DisplayName} {b.Id}")
                    .Concat(RecipeCatalog.Items.Values.Where(i=>Match(i.DisplayName)||Match(i.Subtype))
                        .Select(i=>$"Item {i.DisplayName} {i.Id}"))
                    .Concat(RecipeCatalog.Recipes.Values.Where(r=>Match(r.DisplayName)||Match(r.Subtype))
                        .Select(r=>$"Recipe {r.DisplayName} {r.Id}"));
                return string.Join(Environment.NewLine,results.Take(25).DefaultIfEmpty("No matching loaded definitions"));
            }
            if(args is ["explorer"])
            {
                lock(gate) return (explorer??=CreateExplorer()).TryOpen()?"Explorer ready. Hide the console.":"Close the active HUD editor.";
            }
            if(args is ["grid",var number] && long.TryParse(number,out long grid))
            {
                var group=AssemblyOf(grid);
                var power=GetResourceSupply(grid);
                if(group==null) return "Grid unavailable";
                return $"Grid {grid} | mechanical {string.Join(",",group.Grids.Select(g=>g.Id))} | endpoints {group.Endpoints.Length} | electrical {string.Join(",",GetGridGroup(grid,GridLinkKind.Electrical))} | MW {power?.Consumed}/{power?.Available}";
            }
            if(args is ["routes"])
            {
                foreach(var block in Blocks().Where(b=>b.Info.HasInventory && b.CanEditProperties))
                foreach(var source in GetInventories(block.Id))
                {
                    if(source.Items.Length==0 || source.Connected.Length==0) continue;
                    var item=source.Items[0];
                    var targets=source.Connected.Where(k=>k.BlockId!=block.Id).Distinct().Take(64).ToArray();
                    if(targets.Length==0) continue;
                    var result=await RouteAsync(source.Key,targets,item.Definition,item.Amount,true,token);
                    return $"Preview #{block.Id}/{source.Key.Index} {item.Name} | "+string.Join(", ",result.Steps.Select(s=>$"#{s.Destination.BlockId}/{s.Destination.Index} {s.Status}"));
                }
                return "No connected source with items.";
            }
            if(args is ["events"]) { lock(gate) return history.Count==0?"No recorded changes":string.Join(Environment.NewLine,history); }
            if(args is ["stop"]) { lock(gate) { watch?.Dispose(); watch=null; } return "Watch stopped"; }
            if(args.Length!=2 || !long.TryParse(args[1],out long id) || Block(id) is not {} blockTarget)
                return "Use status, routes, inspect/queue/watch <block ID>, events or stop";
            if(args[0]=="queue")
            {
                var q=await blockTarget.ReadQueueAsync(token);
                return q==null?"Queue unavailable":$"Active {q.Active?.ToString()??"idle"} | Waiting {q.Waiting.Length}"+(q.Waiting.Length==0?"":" | ")+
                    string.Join(", ",q.Waiting.Take(20).Select((v,i)=>$"{i} {v.Recipe} x{v.Batches}"));
            }
            if(args[0]=="watch")
            {
                lock(gate)
                {
                    watch?.Dispose();
                    history.Clear();
                    watch=blockTarget.Watch(update=>
                    {
                        lock(gate)
                        {
                            if(history.Count==64) history.Dequeue();
                            history.Enqueue($"Frame {update.Frame} #{id} {update.Changes} | HUD {update.After?.Device?.ShowOnHud} | enabled {update.After?.Device?.Enabled}");
                        }
                    });
                }
                return $"Watching #{id}";
            }
            if(args[0]!="inspect") return "Unknown debugger action";
            var state=blockTarget.Sample();
            return $"#{id} {state.Device?.Name??blockTarget.Name} | editable {blockTarget.CanEditProperties} | HUD {state.Device?.ShowOnHud} | enabled {state.Device?.Enabled} | links {state.Connections.Length} | queue {state.Queue.Length}";
        });
        if(registration==null) return null;
        void Clear(WorldInfo _) { lock(gate) { watch?.Dispose(); watch=null; history.Clear(); explorer?.Dispose(); explorer=null; } }
        WorldUnloaded+=Clear;
        return new DebugRegistration(()=> { registration.Dispose(); WorldUnloaded-=Clear; lock(gate) { watch?.Dispose(); explorer?.Dispose(); } });
    }

    private sealed class DebugRegistration(Action release) : IDisposable
    {
        private Action? close=release;
        public void Dispose()=>Interlocked.Exchange(ref close,null)?.Invoke();
    }
}
