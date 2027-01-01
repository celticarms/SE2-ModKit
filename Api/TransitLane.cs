namespace SE2ML;

/// <summary>World-space swept volume of a planned flight, including return clearance.</summary>
public sealed record TransitLane(WorldPoint Start, WorldPoint End, double Radius)
{
    public bool Conflicts(TransitLane other)
    {
        // Minimize separation along two finite line segments, including point and parallel cases.
        var u = DistanceVector.Sub(End, Start);
        var v = DistanceVector.Sub(other.End, other.Start);
        var w = DistanceVector.Sub(Start, other.Start);
        double Dot(WorldPoint x, WorldPoint y) => DistanceVector.Dot(x, y);
        double a = Dot(u,u), b = Dot(u,v), c = Dot(v,v), d = Dot(u,w), e = Dot(v,w);
        if (!(Radius >= 0 && other.Radius >= 0 && double.IsFinite(a+c+Dot(w,w)+Radius+other.Radius)))
            throw new ArgumentException("Use finite lanes with nonnegative clearance.");
        double det = a*c-b*b;
        double s = det > 0 ? Math.Clamp((b*e-c*d)/det, 0, 1) : 0;
        double t = c > 0 ? (b*s+e)/c : 0;
        if (t < 0 || t > 1 || c == 0)
        {
            t = Math.Clamp(t, 0, 1);
            s = a > 0 ? Math.Clamp((b*t-d)/a, 0, 1) : 0;
        }
        var gap = Guidance.Add(w, DistanceVector.Sub(FlightMath.Scale(u,s), FlightMath.Scale(v,t)));
        return DistanceVector.Length(gap) <= Radius + other.Radius;
    }
}
