namespace SE2ML;

public sealed partial class ModContext
{
    public bool FleetConflict(long gridId)
    {
        if(GetGrid(gridId) is not {Physics:{} body} ship)throw new InvalidOperationException("Ship physics unavailable.");
        return Crossing(ship,body.LinearVelocity,null);
    }

    internal bool Crossing(GridInfo ship,WorldPoint velocity,long? docking)
    {
        if(ship.Physics is not {} self)return false;
        static WorldPoint Center(GridInfo g)=>g.CellToWorld(((double)g.Bounds.Min.X+g.Bounds.Max.X)/2,
            ((double)g.Bounds.Min.Y+g.Bounds.Max.Y)/2,((double)g.Bounds.Min.Z+g.Bounds.Max.Z)/2);
        var blocks=GetBlocks().ToLookup(b=>b.GridId);
        ship=Tight(ship,blocks);
        var here=Center(ship);
        foreach(var candidate in EntityAccess.Grids.Values)
        {
            if(candidate.Id==ship.Id || candidate.Id==docking || candidate.Physics is not {IsStatic:false} p ||
               p.Speed<.08 && DistanceVector.Length(p.AngularVelocity)<.01)continue;
            var other=Tight(candidate,blocks);
            var size=other.Bounds.SizeMetres;
            var own=ship.Bounds.SizeMetres;
            var margin=.4+Math.Min(1,2*DistanceVector.Length(p.AngularVelocity))*DistanceVector.Length(size);
            double Half(WorldPoint axis,double width)=>margin+.5*(width+
                size.X*Math.Abs(DistanceVector.Dot(axis,other.Right))+
                size.Y*Math.Abs(DistanceVector.Dot(axis,other.Up))+
                size.Z*Math.Abs(DistanceVector.Dot(axis,other.Backward)));
            WorldPoint half=new(Half(ship.Right,own.X),Half(ship.Up,own.Y),Half(ship.Backward,own.Z));
            var offset=Guidance.Local(ship,DistanceVector.Sub(Center(other),here));
            bool Risk(WorldPoint v)=>FlightMath.Sweep(offset,Guidance.Local(ship,
                FlightMath.Scale(DistanceVector.Sub(v,p.LinearVelocity),4)),half);
            if(Risk(velocity) || Risk(self.LinearVelocity))return true;
        }
        return false;
    }
}
