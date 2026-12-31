using SE2ML;

// Use an isolated, unloaded test piston with clear travel. No motion on load.
public sealed class Entry : SE2Mod
{
    ProtectedMachine? active;

    protected override void OnLoad()
    {
        Api.RegisterCommand(Api.Id,"cycle <piston ID> | stop",async (args, token) =>
        {
            if(args is ["stop"]){
                Volatile.Read(ref active)?.EmergencyStop();
                return "Stop requested";
            }
            if(args is not ["cycle",var key] || !long.TryParse(key,out var id) ||
                Api.Block(id) is not {} piston || Api.GetDevice(id)?.Piston is not {Velocity:0} p ||
                Api.GetConnection(id) is not {Attached:true,OtherGridId:long head})
                return $"Use {Api.Id} cycle <idle piston ID> in a test world";
            if(p.Position+.25>p.MaxLimit)return "Leave at least 25 cm of extension available.";
            double Load()=>Api.GetGrid(head)?.Physics?.Mass??double.NaN;
            var controller=new ProtectedMachine(new AxisAssembly(piston),5000,Load);
            if(Interlocked.CompareExchange(ref active,controller,null)!=null)return "Already cycling";
            try{
                var slide=new MachineAxis("slide",piston,.15f);
                var cycle=new MachineProgram()
                    .Move("advance",slide.At(p.Position+.25))
                    .WaitFor("at rest",()=>Api.GetDevice(id)?.Piston?.Velocity==0,TimeSpan.FromSeconds(2))
                    .Move("return",slide.At(p.Position));
                var result=await controller.ExecuteAsync(cycle,token);
                return result.Completed?"Cycle complete":$"Stopped at {result.Step} ({result.Fault})";
            }
            finally{Interlocked.Exchange(ref active,null);}
        });
    }
}
