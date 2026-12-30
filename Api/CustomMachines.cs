namespace SE2ML;

/// <summary>Definition IDs from a generated project's ContentIds.json.</summary>
public sealed record MachineDefinition(Guid Block, Guid Recipe, Guid Item)
{
    public bool Matches(BlockInfo info) => Block!=Guid.Empty && info.DefinitionId==Block && info.HasProduction;

    public MachineRecipes Resolve(Block block)
    {
        if(!block.Exists || !Matches(block.Info) ||
            block.Context.GetMachineRecipes(block.Id) is not { InputIndex:not null, OutputIndex:not null } machine ||
            !machine.Recipes.Contains(Recipe) ||
            !block.Context.RecipeCatalog.Recipes.TryGetValue(Recipe,out var recipe) ||
            !recipe.Outputs.Any(o=>o.Item==Item && o.Amount>0))
            throw new InvalidOperationException("Missing or incompatible production block, recipe or output.");
        return machine;
    }

    /// <summary>Route at most the missing inputs for one batch. Earlier moves remain if a later move fails.</summary>
    public async Task<IReadOnlyList<RouteResult>> SupplyAsync(Block block,InventoryKey source,
        bool preview=true,CancellationToken token=default)
    {
        var machine=Resolve(block);
        var api=block.Context;
        var input=new InventoryKey(block.Id,machine.InputIndex!.Value);
        var inventory=api.GetInventory(input)??throw new InvalidOperationException("Input unavailable.");
        List<RouteResult> results=[];
        foreach(var group in api.RecipeCatalog.Recipes[Recipe].Inputs.GroupBy(i=>i.Item))
        {
            decimal missing=group.Sum(i=>i.Amount)-inventory.GetAmount(group.Key);
            if(missing<=0) continue;
            if(!block.Exists) throw new InvalidOperationException("Machine removed.");
            results.Add(await api.RouteAsync(source,[input],group.Key,missing,preview,token).ConfigureAwait(false));
        }
        return results;
    }

    /// <summary>Plan or supply and enqueue one batch on a stationary production grid.
    /// Stock already transferred stays in the input if the machine becomes busy.</summary>
    public async Task<ProductionDecision> StartBuildingBatchAsync(Block block,InventoryKey source,
        bool preview=true,CancellationToken token=default)
    {
        var api=block.Context;
        var machine=Resolve(block);
        if(api.GetGrid(block.Info.GridId)?.IsStatic!=true || source.BlockId==block.Id ||
            api.GetBlock(source.BlockId)?.GridId!=block.Info.GridId)
            throw new ArgumentException("Use external cargo on the same static grid.");
        var output=api.GetInventory(new(block.Id,machine.OutputIndex!.Value))??
            throw new InvalidOperationException("Missing output.");
        decimal target=output.GetAmount(Item)+api.RecipeCatalog.Recipes[Recipe].Outputs.Where(i=>i.Item==Item).Sum(i=>i.Amount);
        var plan=await ProduceAsync(block,target,true,token).ConfigureAwait(false);
        if(plan.Status!="Planned")return plan;
        var input=api.GetInventory(new(block.Id,machine.InputIndex!.Value));
        var cargo=api.GetInventory(source);
        if(input==null || cargo==null || api.RecipeCatalog.Recipes[Recipe].Inputs.GroupBy(i=>i.Item)
            .Any(g=>input.GetAmount(g.Key)+cargo.GetAmount(g.Key)<g.Sum(i=>i.Amount)))
            return plan with {Status="MissingInputs",Batches=0};
        var routes=await SupplyAsync(block,source,preview,token).ConfigureAwait(false);
        if(routes.Any(r=>r.Steps.Sum(s=>preview?s.MassLimitedAmount:s.Moved)<r.Requested))
            return plan with {Status="MissingInputs",Batches=0};
        if(preview)return plan;
        if(api.GetGrid(block.Info.GridId)?.IsStatic!=true)return plan with {Status="GridChanged",Batches=0};
        return await ProduceAsync(block,target,false,token).ConfigureAwait(false);
    }

    /// <summary>Send this recipe's product from the machine's native output port.</summary>
    public Task<RouteResult> CollectAsync(Block block,InventoryKey destination,decimal amount,
        bool preview=true,CancellationToken token=default)
    {
        var machine=Resolve(block);
        return block.Context.RouteAsync(new(block.Id,machine.OutputIndex!.Value),[destination],Item,amount,preview,token);
    }

    public Task<ProductionDecision> ProduceAsync(Block block,decimal target,bool preview=true,CancellationToken token=default)
    {
        Resolve(block);
        return block.RestockAsync(new(Recipe,Item,target),preview,token);
    }
}

public sealed partial class TerminalControls
{
    /// <summary>Only show and dispatch controls for this exact native block definition.</summary>
    public IDisposable RegisterBlockTab(Guid definition,string title,Func<Block,IReadOnlyList<TerminalWidget>> build)
    {
        if(definition==Guid.Empty) throw new ArgumentException("Expected a block definition.",nameof(definition));
        ArgumentNullException.ThrowIfNull(build);
        return RegisterTab(title,block=>block.Info.DefinitionId==definition ? build(block) : []);
    }
}

/// <summary>One repeating linear brightness curve with uniform or explicitly timed keyframes.</summary>
public sealed class EmissiveAnimation
{
    private readonly float[] values;
    public TimeSpan Period { get; }
    private readonly AnimationTimeline? timeline;
    internal AnimationTimeline? Motion=>timeline;
    internal Guid Tool { get; }
    public EmissiveAnimation(AnimationTimeline curve,Guid tool):this(curve)=>Tool=tool;
    public EmissiveAnimation(AnimationTimeline curve)
    {
        timeline=curve??throw new ArgumentNullException(nameof(curve));
        Period=TimeSpan.FromSeconds(curve.Duration);
        values=[];
    }
    public EmissiveAnimation(TimeSpan period,params float[] keyframes)
    {
        if(period<=TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(period));
        if(keyframes is not { Length: >=2 and <=256 } || keyframes.Any(v=>!(v is >=0 and <=1)))
            throw new ArgumentException("Use 2–256 brightness values from zero to one.",nameof(keyframes));
        Period=period;
        values=(float[])keyframes.Clone();
    }
    public float Sample(TimeSpan elapsed)
    {
        if(elapsed<TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        if(timeline!=null)return timeline.Sample(elapsed.TotalSeconds).Light;
        double p=(elapsed.Ticks%Period.Ticks)/(double)Period.Ticks*(values.Length-1);
        int i=Math.Min((int)p,values.Length-2);
        return (float)(values[i]+(values[i+1]-values[i])*(p-i));
    }
}

public sealed partial class ModContext
{
    /// <summary>Drive a material and positional effect while a placed production machine advances.</summary>
    public IDisposable RegisterMachineEffects(MachineDefinition machine,string? part,HudColor color,
        EmissiveAnimation animation,string? sound=null,float volume=0.5f)
    {
        return BindEffects(machine,part,color,animation,sound,volume,null);
    }

    public IDisposable RegisterMachineWave(MachineDefinition machine,WaveEffect clip,string? part,
        HudColor color,EmissiveAnimation animation,float volume=0.5f)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return BindEffects(machine,part,color,animation,null,volume,clip);
    }

    private IDisposable BindEffects(MachineDefinition machine,string? part,HudColor color,
        EmissiveAnimation animation,string? sound,float volume,WaveEffect? wave)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(animation);
        if(sound!=null && !SoundStage.SupportedPath(sound)) throw new ArgumentException("Expected a game effect path.",nameof(sound));
        if(volume is not (>=0 and <=1)) throw new ArgumentOutOfRangeException(nameof(volume));
        if(part!=null) ArgumentException.ThrowIfNullOrWhiteSpace(part);
        return RegisterBlockComponent(machine.Matches,b=>new MachineEffects(this,b,machine,part,color,animation,sound,volume,wave),2);
    }

    private sealed class MachineEffects(ModContext api,Block block,MachineDefinition machine,string? part,
        HudColor color,EmissiveAnimation animation,string? sound,float volume,WaveEffect? wave):IBlockComponent
    {
        private SoundPlayback? voice;
        private readonly System.Diagnostics.Stopwatch clock=new();
        private bool applied;
        public void Update(ClientFrame frame)
        {
            var state=api.GetMachineRecipes(block.Id)?.State;
            if(state?.Progress is not >0 || state.Queue.IsDefaultOrEmpty || state.Queue[0].Recipe!=machine.Recipe ||
                api.GetDevice(block.Id)?.Working==false)
            {
                Dispose();
                return;
            }
            var position=api.GetEntity(block.Id)?.Position;
            if(!clock.IsRunning)
            {
                clock.Restart();
                if(wave!=null) voice=api.PlayEffect(wave,volume,true);
                else if(sound!=null && position.HasValue) voice=api.PlaySound(sound,position,volume);
            }
            if(wave==null && position.HasValue && voice?.IsPlaying==true) voice.MoveTo(position.Value);
            if(animation.Tool!=Guid.Empty && animation.Motion is {} motion)
                api.TrySetToolTravel(block.Id,animation.Tool,motion.Sample(clock.Elapsed.TotalSeconds).Travel);
            if(part!=null) applied|=api.TrySetEmissive(block.Id,part,new(color,animation.Sample(clock.Elapsed)));
        }
        public void Dispose()
        {
            voice?.Stop(true);
            voice=null;
            clock.Reset();
            if(applied && part!=null) api.TrySetEmissive(block.Id,part,null);
            applied=false;
        }
    }
}
