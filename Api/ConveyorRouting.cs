using System.Collections.Immutable;

namespace SE2ML;

public sealed record ConveyorPlan(decimal Requested,bool Preview,ImmutableArray<RouteStep> Steps)
{
    public decimal Moved=>Steps.Sum(x=>x.Moved);
    public decimal Allocated=>Preview?Steps.Where(x=>x.Status=="Connected").Sum(x=>x.MassLimitedAmount):Moved;
    public decimal Remaining=>Requested-Allocated;
}

public sealed partial class ModContext
{
    /// <summary>Distribute a quantity in priority order. Each destination is checked live. Earlier moves are final.</summary>
    public async Task<ConveyorPlan> DistributeAsync(InventoryKey source,IEnumerable<InventoryKey> priority,
        Guid item,decimal amount,bool preview=true,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(priority);
        var targets=priority.Take(65).ToArray();
        if(targets.Length is 0 or >64 || targets.Distinct().Count()!=targets.Length ||
            targets.Any(x=>x.BlockId==source.BlockId) || item==Guid.Empty || amount<=0)
            throw new ArgumentException("Choose 1–64 distinct destinations on other blocks and a positive quantity.");
        using var active=CancellationTokenSource.CreateLinkedTokenSource(token,JobStopping);
        decimal left=amount;
        var steps=ImmutableArray.CreateBuilder<RouteStep>();
        foreach(var dest in targets){
            if(left<=0)break;
            var result=await RouteAsync(source,[dest],item,left,preview,active.Token).ConfigureAwait(false);
            foreach(var step in result.Steps){
                steps.Add(step);
                left-=preview && step.Status=="Connected"?step.MassLimitedAmount:step.Moved;
            }
        }
        return new(amount,preview,steps.ToImmutable());
    }
}
