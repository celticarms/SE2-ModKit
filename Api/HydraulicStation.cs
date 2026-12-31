namespace SE2ML;

/// <summary>Orifice estimate for the SDK fluid (1000 kg/m³). Area in square millimetres.
/// Each simulation interval is at most 60 seconds, rounded to the nearest millilitre.</summary>
public readonly record struct HydraulicLeak(double AreaMm2,double DischargeCoefficient=.62)
{
    public decimal Litres(double pressureMPa,TimeSpan elapsed)
    {
        if(!(AreaMm2 is >=0 and <=10000 && DischargeCoefficient is >0 and <=1 &&
            pressureMPa is >=0 and <=100 && elapsed.TotalSeconds is >=0 and <=60))
            throw new ArgumentOutOfRangeException();
        return Math.Round((decimal)(.001*AreaMm2*DischargeCoefficient*Math.Sqrt(2000*pressureMPa)*elapsed.TotalSeconds),3);
    }
}

/// <summary>Project-specific definition IDs emitted by Block Studio for the five hydraulic assets.</summary>
public sealed record HydraulicParts(Guid Pump,Guid Reservoir,Guid Chamber,Guid Pipe,Guid Fluid)
{
    /// <summary>Bind one matching station. Pass an explicit subset when a grid has multiple circuits.</summary>
    public HydraulicStation Bind(IEnumerable<Block> members,decimal litres)
    {
        var blocks=members.ToArray();
        Block Find(Guid id)=>blocks.Single(b=>b.Exists && b.Info.DefinitionId==id);
        return new(Find(Pump),Find(Reservoir),Find(Chamber),Find(Pipe),Fluid,litres);
    }
}

/// <summary>Bind a powered drive and two dedicated, connected inventories on its grid.
/// One unit of the selected divisible commodity represents one litre at stroke endpoints.</summary>
public sealed class HydraulicStation
{
    readonly Block motor,reservoir,chamber;
    readonly Block? pipe;
    readonly Guid fluid;
    readonly ModContext api;
    readonly InventoryKey supply,returnLine;
    readonly decimal total;
    int transferring;

    public HydraulicStation(Block motor,Block reservoir,Block chamber,Guid fluid,decimal litres)
    {
        this.motor=motor;
        this.reservoir=reservoir;
        this.chamber=chamber;
        this.fluid=fluid;
        api=motor.Context;
        if(litres<=0 || !api.RecipeCatalog.Items.TryGetValue(fluid,out var item) || !item.Divisible ||
            new[]{motor,reservoir,chamber}.DistinctBy(b=>b.Id).Count()!=3 ||
            reservoir.Context!=api || chamber.Context!=api)throw new ArgumentException("Select a motor, two vessels and a divisible fluid.");
        supply=new(reservoir.Id,0);
        returnLine=new(chamber.Id,0);
        total=litres;
    }

    /// <summary>Require a dedicated inline pipe as well as a live conveyor route between the two vessels.</summary>
    public HydraulicStation(Block motor,Block reservoir,Block chamber,Block pipe,Guid fluid,decimal litres)
        :this(motor,reservoir,chamber,fluid,litres)
    {
        if(pipe.Context!=api || pipe.Id==motor.Id || pipe.Id==reservoir.Id || pipe.Id==chamber.Id)
            throw new ArgumentException("Select a separate pipe in the same session.");
        this.pipe=pipe;
    }

    decimal Read(InventoryKey vessel)=>api.GetInventory(vessel)?.Items.Where(i=>i.Definition==fluid).Sum(i=>i.Amount)??-1;
    public decimal ReservoirLitres=>Read(supply);
    public decimal ChamberLitres=>Read(returnLine);
    public ResourceInput? Electricity=>api.GetResourceInputs(motor.Id).FirstOrDefault(r=>r.Resource=="Electricity");

    public MachineFault Inspect()
    {
        if(pipe!=null && (!pipe.Exists || api.GetBlock(pipe.Id)?.GridId!=api.GetBlock(motor.Id)?.GridId))
            return MachineFault.FluidLoss;
        if(!motor.Exists || !reservoir.Exists || !chamber.Exists || api.GetBlock(motor.Id)?.GridId is not long grid ||
            api.GetBlock(reservoir.Id)?.GridId!=grid || api.GetBlock(chamber.Id)?.GridId!=grid || api.GetDevice(motor.Id) is not {Functional:true})
            return MachineFault.MechanicalFailure;
        if(api.GetDevice(motor.Id) is not {Enabled:true,Working:true} || Electricity is not {IsPowered:true})
            return MachineFault.PowerLoss;
        var a=ReservoirLitres;
        var b=ChamberLitres;
        return a>=0 && b>=0 && Math.Abs(a+b-total)<=.001m && api.GetInventory(supply)?.Connected.Contains(returnLine)==true
            ? MachineFault.None : MachineFault.FluidLoss;
    }

    /// <summary>Consume fluid from the reservoir for one simulated leak interval.
    /// Use the mod scheduler. Return the quantity SE2 removed in litres.</summary>
    public async Task<decimal> LeakAsync(HydraulicLeak leak,double pressureMPa,TimeSpan elapsed,CancellationToken token=default)
    {
        decimal request=leak.Litres(pressureMPa,elapsed);
        if(Interlocked.Exchange(ref transferring,1)!=0)throw new InvalidOperationException("Station busy.");
        try{
            var available=ReservoirLitres;
            if(available<=0 || request==0)return 0;
            return await api.RemoveItemsAsync(supply,fluid,Math.Min(available,request),token).ConfigureAwait(false);
        }finally{Volatile.Write(ref transferring,0);}
    }

    /// <summary>Move replacement fluid from connected stock, limited by the measured deficit.</summary>
    public async Task<decimal> RefillAsync(InventoryKey source,CancellationToken token=default)
    {
        if(source==supply || source==returnLine)throw new ArgumentException("Use a separate stock inventory.");
        if(Interlocked.Exchange(ref transferring,1)!=0)throw new InvalidOperationException("Station busy.");
        try{
            decimal a=ReservoirLitres,b=ChamberLitres;
            if(a<0 || b<0 || a+b>=total)return 0;
            return (await api.RouteAsync(source,[supply],fluid,total-a-b,false,token).ConfigureAwait(false)).Moved;
        }finally{Volatile.Write(ref transferring,0);}
    }

    /// <summary>Advance the physical inventory balance after a verified stroke. On failure inspect both
    /// inventories before retrying. Native transfers may have partially completed.</summary>
    public async Task<bool> CommitAsync(HydraulicStroke stroke,CancellationToken token=default)
    {
        if(Interlocked.Exchange(ref transferring,1)!=0)return false;
        try{
            var tank=stroke.TankAfter;
            if(!double.IsFinite(stroke.SupplyLitres) || !double.IsFinite(stroke.ReturnLitres) ||
               stroke.SupplyLitres<0 || stroke.ReturnLitres<0 || !double.IsFinite(tank.Litres) || tank.Litres<0 || tank.Litres>tank.Capacity ||
               tank.Capacity!=(double)total || Inspect()!=MachineFault.None)return false;
            decimal target=Math.Round((decimal)tank.Litres,3);
            decimal delta=ReservoirLitres-target;
            if(Math.Abs((double)delta-(stroke.SupplyLitres-stroke.ReturnLitres))>.0011)return false;
            if(delta!=0){
                var (from,to)=delta>0?(supply,returnLine):(returnLine,supply);
                var result=await api.RouteAsync(from,[to],fluid,Math.Abs(delta),false,token).ConfigureAwait(false);
                if(result.Moved!=Math.Abs(delta))return false;
            }
            for(int i=0;i<20;i++){
                if(ReservoirLitres==target && ChamberLitres==total-target && Inspect()==MachineFault.None)return true;
                await Task.Delay(100,token).ConfigureAwait(false);
            }
            return false;
        }finally{Volatile.Write(ref transferring,0);}
    }
}
