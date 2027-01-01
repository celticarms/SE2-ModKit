namespace SE2ML;

public sealed record FlightEnergy(double StoredMWh,double CapacityMWh)
{
    public double Percent=>CapacityMWh>0?100*StoredMWh/CapacityMWh:
        throw new InvalidOperationException("No battery capacity available.");
}

public sealed record TankLevel(Guid Resource,double Liters,double CapacityLiters)
{
    public double Percent=>CapacityLiters>0?100*Liters/CapacityLiters:
        throw new InvalidOperationException("Unknown tank capacity.");
}

public sealed partial class ModContext
{
    public FlightEnergy ReadFlightEnergy(long gridId)
    {
        double stored=0,capacity=0;
        foreach(var b in GetBlocks().Where(b=>b.GridId==gridId))
            if(GetDevice(b.Id) is {Functional:true,Battery:{CapacityMWh:>0} battery})
            {
                stored+=battery.CurrentMWh;
                capacity+=battery.CapacityMWh;
            }
        return new(stored,capacity);
    }

    public TankLevel? ReadTankLevel(long blockId)
    {
        if(GetBlock(blockId) is not {} block ||
           Specializations.GetValueOrDefault(block.DefinitionId) is not GasTankSpec {CapacityLiters:>0} tank ||
           GetDevice(blockId)?.FillRatio is not float ratio || !(ratio is >=0 and <=1))return null;
        return new(tank.ResourceId,ratio*(double)tank.CapacityLiters,tank.CapacityLiters);
    }
}
