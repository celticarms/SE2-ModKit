namespace SE2ML;

public readonly record struct ArmPose(double Shoulder,double Elbow);
public readonly record struct LiftPose(double Height,double Angle);

/// <summary>Coordinates are local metres. All returned angles are radians.</summary>
public static class Kinematics
{
    /// <summary>Two revolute joints in the XY plane, measured from +X. Elbow is relative to link one.</summary>
    public static ArmPose SolveArm(double first,double second,double x,double y,bool reverse=false)
    {
        double r=double.Hypot(x,y);
        if(!(first>0 && second>0 && double.IsFinite(first+second+r) && r>0 &&
            r>=Math.Abs(first-second) && r<=first+second))throw new ArgumentOutOfRangeException(nameof(x),"Unreachable or singular arm target.");
        double scale=Math.Max(first,second);
        double a=first/scale,b=second/scale,d=r/scale;
        double elbow=Math.Acos(Math.Clamp((d*d-a*a-b*b)/(2*a*b),-1,1))*(reverse?-1:1);
        double shoulder=Math.Atan2(y,x)-Math.Atan2(b*Math.Sin(elbow),a+b*Math.Cos(elbow));
        if(!double.IsFinite(shoulder+elbow))throw new ArgumentOutOfRangeException(nameof(first));
        return new(Math.IEEERemainder(shoulder,Math.Tau),elbow);
    }

    /// <summary>Vertical lift with fixed tool radius, Y up, positive turn from +X toward +Z.</summary>
    public static LiftPose SolveLift(double radius,double travel,double x,double y,double z)
    {
        if(!(radius>0 && travel>0 && double.IsFinite(radius+travel) && y>=0 && y<=travel &&
             Math.Abs(double.Hypot(x,z)-radius)<=radius*1e-6))throw new ArgumentOutOfRangeException(nameof(x),"Outside cylindrical workspace.");
        return new(y,Math.Atan2(z,x));
    }
}

/// <summary>Portable Block Studio waypoint on a one-metre reference circle.</summary>
public sealed record MachineWaypoint(double X,double Height,double Z)
{
    public LiftPose Resolve(double travel)=>Kinematics.SolveLift(1,travel,X,Height,Z);
}
