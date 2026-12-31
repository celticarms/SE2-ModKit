namespace SE2ML;

/// <summary>World-aligned obstacle estimate with current linear velocity and a bound on rotational travel.</summary>
public sealed record MovingObstacle(WorldObstacle Source,WorldPoint Velocity,double RotationMetresPerSecond)
{
    public MotionBox Forecast(double seconds)
    {
        if(!(seconds is >=0 and <=5)||!(RotationMetresPerSecond>=0 && double.IsFinite(RotationMetresPerSecond)))
            throw new ArgumentOutOfRangeException();
        var b=Source.Bounds;
        b.Validate();
        double pad=RotationMetresPerSecond*seconds;
        double x=Velocity.X*seconds/2,y=Velocity.Y*seconds/2,z=Velocity.Z*seconds/2;
        var estimate=new MotionBox(new(b.Center.X+x,b.Center.Y+y,b.Center.Z+z),
            new(b.Half.X+Math.Abs(x)+pad,b.Half.Y+Math.Abs(y)+pad,b.Half.Z+Math.Abs(z)+pad));
        estimate.Validate();
        return estimate;
    }
}

public sealed partial class ModContext
{
    /// <summary>Scan a region larger than the intended motion to include approaching bodies.</summary>
    public MovingObstacle[] ScanMovingObstacles(MotionBox region,IEnumerable<long>? exclude=null)
    {
        double Norm(WorldPoint v)=>double.Hypot(double.Hypot(v.X,v.Y),v.Z);
        return ScanObstacles(region,exclude).Select(item=>{
            var grid=GetGrid(item.GridId)??throw new InvalidOperationException("Grid unloaded while scanning");
            if(grid.IsStatic==true)return new MovingObstacle(item,default,0);
            var physics=grid.Physics??throw new InvalidOperationException("Missing obstacle physics");
            var omega=Norm(physics.AngularVelocity);
            double radius=0;
            if(omega>0){
                var c=physics.CenterOfMassWorld??throw new InvalidOperationException("Missing centre of mass");
                var p=item.Bounds.Center;
                radius=Norm(new(p.X-c.X,p.Y-c.Y,p.Z-c.Z))+Norm(item.Bounds.Half);
            }
            return new MovingObstacle(item,physics.LinearVelocity,omega*radius);
        }).ToArray();
    }
}

public static class DynamicAvoidance
{
    /// <summary>Replan from current feedback using fresh obstacle samples. Stop if no route exists.</summary>
    public static WorldPoint[] Replan(WorldPoint current,WorldPoint goal,WorldPoint half,MotionBox workspace,
        IEnumerable<MovingObstacle> samples,double lookAhead,int resolution=14,CancellationToken token=default)
    {
        if(!(lookAhead is >0 and <=5))throw new ArgumentOutOfRangeException(nameof(lookAhead));
        return SpatialPlanner.Plan(current,goal,half,workspace,samples.Select(o=>o.Forecast(lookAhead)),resolution,token);
    }
}
