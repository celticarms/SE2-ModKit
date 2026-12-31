using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using Data = Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent.StaticItemConverterData;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,ItemConverterComponent> machines = new();
    private static readonly FieldInfo? Sink = typeof(PowerableBlockComponent)
        .GetField("_sink",BindingFlags.NonPublic | BindingFlags.Instance);

    private static ItemConverterComponent? Converter(CubeBlockComponent block)
    {
        foreach (var item in block.Entity.Components)
            if (item is ItemConverterComponent converter) return converter;
        return null;
    }

    private async Task<ProductionTrial> Production(long id,float? speed,decimal? yield,bool trial,decimal? demand)
    {
        if (closed) throw new InvalidOperationException("Session closed");
        var scene = Session.Scene;
        await scene.MoveToDCS();
        if (closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading ||
            !machines.TryGetValue(id,out var machine))
            throw new InvalidOperationException("Production block unavailable");
        if(upgrades.ContainsKey(id) && (speed!=null || trial || demand!=null))
            throw new InvalidOperationException("Remove production upgrades before direct overrides.");
        var data = machine.Entity.Data;
        if (!data.TryGet<Data>(out var original)) throw new InvalidOperationException("Missing converter data");
        DEntityContext sink = default;
        ResourceNode node = default;
        var hasSink = powered.TryGetValue(id,out var power) && power.Enabled && power.Functional &&
            Sink?.GetValue(power) is DEntityContext handle && (sink = handle).TryGet(out node);

        ProductionState Read()
        {
            var value = data.Get<Data>();
            return new(value.SpeedMultiplier,(decimal)value.EfficiencyMultiplier,
                (decimal)machine.Definition.ConsumedResource,
                hasSink ? (decimal)sink.Get<ResourceNode>().MaxResourcesIn : null,machine.Crafting,
                hasSink ? (sink.TryGet<ResourceFlow>(out var flow) ? (decimal)flow.CurrentFlow : 0m) : null);
        }

        var before = Read();
        if (demand is decimal amount)
        {
            if (!hasSink) throw new InvalidOperationException("No active power sink");
            if (amount > Math.Max(before.RatedDemand,before.RequestedPower ?? 0))
                throw new ArgumentOutOfRangeException(nameof(demand));
            var adjusted = node;
            adjusted.MaxResourcesIn = (FixedPoint)amount;
            sink.Set(adjusted);
            var current = Read();
            return new(before,current,current);
        }
        if (!trial && speed == null) return new(before,before,before);
        var updated = original;
        updated.SpeedMultiplier = speed ?? before.Speed * 1.25f;
        updated.EfficiencyMultiplier = (FixedPoint)(yield ?? before.Yield * 1.1m);
        var written = false;
        var sinkWritten = false;
        ProductionState changed;
        try
        {
            written = data.TryWrite(updated);
            if (!written) throw new InvalidOperationException("Converter write failed");
            if (trial && hasSink)
            {
                var temporary = node;
                temporary.MaxResourcesIn = (FixedPoint)(before.RequestedPower > 0 ? before.RequestedPower.Value * 0.9m : 1m);
                sinkWritten = sink.TryWrite(temporary);
            }
            changed = Read();
        }
        finally
        {
            if (trial)
            {
                try { if (sinkWritten) sink.Set(node); }
                finally { if (written) data.Set(original); }
            }
        }
        var final = Read();
        if (trial && final != before) throw new InvalidOperationException("Restoration mismatch");
        return new(before,changed,final);
    }
}
