using SE2ML;

// Read-only custom node. Does not move the machine or change the world.
public sealed class Entry : SE2Mod
{
    protected override void OnLoad()
    {
        Api.RegisterCommand(Api.Id,"<block ID>   Count nearby obstacles on other grids",async (args, token)=>{
            if(args is not [var key] || !long.TryParse(key,out var id) ||
               Api.Block(id) is not {} block || block.Info.Properties is not {} p ||
               Api.GetGrid(block.Info.GridId) is not {} grid)return $"Use {Api.Id} <block ID> in a loaded world.";
            var center=grid.CellToWorld(((double)p.Min.X+p.Max.X)/2,((double)p.Min.Y+p.Max.Y)/2,((double)p.Min.Z+p.Max.Z)/2);
            var nodes=new NodeLibrary();
            int count=0;
            nodes.Register("Nearby.Clear",(node,ct)=>{
                ct.ThrowIfCancellationRequested();
                if(!int.TryParse(node.Argument,out int radius)||radius is <1 or >50)
                    throw new ArgumentException("Expected a radius in metres from 1 to 50.");
                var region=new MotionBox(center,new(radius,radius,radius));
                count=Api.ScanObstacles(region,[grid.Id]).Length;
                return Task.FromResult(count==0);
            });
            var graph=new ControlGraph(1,[new ControlNode(1,"Nearby.Clear",0,0){Argument="10"}]);
            bool clear=await graph.RunNodesAsync(nodes,token);
            return $"Streamed block envelopes inside 20 m cube on other grids: {count}. Clear: {clear}";
        });
    }
}
