using SE2ML;

internal static class AutomationProbe
{
    private sealed class Counter(Action tick,Action dispose): IBlockComponent
    {
        public void Update(ClientFrame frame)=>tick();
        public void Dispose()=>dispose();
    }

    internal static async Task Stock(ModContext api,Block block,StockTarget target)
    {
        var id=block.Id;
        var saved=InventoryAccess.For(id);
        InventoryAccess.Publish(id,[new(new(id,0),0,100,null,null,[],[])]);
        RecipeAccess.Machines[id]=new(null,0,1,1,[],[target.Recipe]);
        var queue=new QueueSnapshot(id,null,[]);
        int writes=0;
        Operations.Queue=(_,request,_)=>{
            if(request?.Append is {} addition)
            {
                writes++;
                queue=queue with { Waiting=[addition] };
            }
            return Task.FromResult<QueueSnapshot?>(queue);
        };
        try
        {
            if((await block.RestockAsync(target)).Status!="Planned" || writes!=0) throw new Exception("Preview mutated queue");
            var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var job=block.MaintainStock(target,TimeSpan.FromSeconds(1),result=>
            {
                if(result.Status=="Busy") done.TrySetResult(result.Status);
            });
            await done.Task.WaitAsync(TimeSpan.FromSeconds(6));
            if(writes!=1 || queue.Waiting.Single().Batches!=2) throw new Exception("Duplicate order or wrong quantity");
            Console.WriteLine("Stock loop scheduled two batches once and refused to overlap.");
        }
        finally
        {
            Operations.Queue=null;
            RecipeAccess.Machines.TryRemove(id,out _);
            InventoryAccess.Publish(id,saved);
        }
    }

    internal static async Task Check(ModContext api,Block block,Action tick)
    {
        int attached=0,updated=0,disposed=0;
        using(var registration=api.RegisterBlockComponent(info=>info.Id==block.Id,_=>
        {
            attached++;
            return new Counter(()=>updated++,()=>disposed++);
        },2))
        {
            tick(); tick(); tick();
        }
        tick();
        if(attached!=1 || updated!=1 || disposed!=1) throw new Exception("Component lifetime.");
        var order=new StockTarget(Guid.NewGuid(),Guid.NewGuid(),17,3);
        if(order.Plan(0,2)!=3 || order.Plan(14,2)!=2 || order.Plan(17,1)!=0) throw new Exception("Batch cap or rounding.");
        var old=ConnectionAccess.Current;
        var a=block.Info.GridId;
        long b=99;
        var other=api.Blocks().First(x=>x.Id!=block.Id);
        try
        {
            EntityAccess.Grids[a]=new(a,"A",default,1,true,default,default,default,default);
            EntityAccess.Grids[b]=new(b,"B",default,1,false,default,default,default,default);
            ConnectionAccess.Current=new([], [a,b],[(a,b,GridLinkKind.Mechanical)]);
            if(api.AssemblyOf(a)?.Subgrids.Single().Id!=b) throw new Exception("Subgrid");
            int changes=0;
            using var watch=api.WatchAssembly(a,_=>changes++);
            ConnectionAccess.Current=new([],[a,b],[]);
            tick(); tick();
            if(changes!=1) throw new Exception("Assembly change");
            ResourceAccess.Inputs[block.Id]=[new("Electricity",5,4,4)];
            ResourceAccess.Inputs[other.Id]=[new("Electricity",6,5,4)];
            var plan=await api.DistributeAsync(a,"Electricity",6,[block.Id,other.Id]);
            var writes=new List<(long,float)>();
            ResourceAccess.Request=(id,_,_,amount,_,_)=>{ writes.Add((id,amount)); return Task.FromResult(true); };
            var denied=false;
            try { await api.DistributeAsync(a,"Electricity",6,[block.Id,other.Id],false); }
            catch(InvalidOperationException) { denied=true; }
            if(!denied || writes.Count!=0) throw new Exception("Unauthorized budget");
            OwnershipAccess.Blocks[other.Id]=new(other.Id,a,2,1,true,true,true);
            var applied=await api.DistributeAsync(a,"Electricity",6,[block.Id,other.Id],false);
            if(!applied.Allocations[1].Applied || writes.Single()!=(other.Id,2f)) throw new Exception("Budget write");
            if(plan.Assigned!=6 || plan.Allocations[1].Assigned!=2 || plan.Allocations.Any(r=>r.Applied))
                throw new Exception("Demand priority");
        }
        finally
        {
            ResourceAccess.Request=null;
            OwnershipAccess.Blocks.TryRemove(other.Id,out _);
            ConnectionAccess.Current=old;
            EntityAccess.Grids.TryRemove(a,out _);
            EntityAccess.Grids.TryRemove(b,out _);
            ResourceAccess.Inputs.TryRemove(block.Id,out _);
            ResourceAccess.Inputs.TryRemove(other.Id,out _);
        }
        Console.WriteLine("Component lifetime, batch limits, subgrid membership, unlink and priority budget passed.");
    }
}
