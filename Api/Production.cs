namespace SE2ML;

public sealed record ProductionState(float Speed, decimal Yield, decimal RatedDemand,
    decimal? RequestedPower, bool Crafting, decimal? CurrentFlow);
public sealed record ProductionTrial(ProductionState Before, ProductionState Changed, ProductionState Restored);
internal static class ProductionAccess
{
    internal static Func<long,float?,decimal?,bool,decimal?,Task<ProductionTrial>>? Handler;
    internal static Task<ProductionTrial> Run(long id,float? speed=null,decimal? yield=null,bool trial=false,decimal? demand=null)
    {
        if (speed.HasValue && (!float.IsFinite(speed.Value) || speed <= 0 || speed > 100))
            throw new ArgumentOutOfRangeException(nameof(speed));
        if (yield is < 0.000001m or > 100m) throw new ArgumentOutOfRangeException(nameof(yield));
        if (demand is < 0 or > 1000000m) throw new ArgumentOutOfRangeException(nameof(demand));
        return (Volatile.Read(ref Handler) ?? throw new InvalidOperationException("No native session"))(id,speed,yield,trial,demand);
    }
}
