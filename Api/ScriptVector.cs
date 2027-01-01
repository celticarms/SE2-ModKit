namespace SE2ML;

public static class ScriptVector
{
    public static WorldPoint Scale(WorldPoint v,double factor)=>FlightMath.Scale(v,factor);
    public static WorldPoint Unit(WorldPoint v)=>Guidance.Unit(v);
    public static WorldPoint Add(WorldPoint a,WorldPoint b)=>Guidance.Add(a,b);
    public static WorldPoint Sub(WorldPoint a,WorldPoint b)=>DistanceVector.Sub(a,b);
    public static double Dot(WorldPoint a,WorldPoint b)=>DistanceVector.Dot(a,b);
    public static double Length(WorldPoint a)=>DistanceVector.Length(a);
}
