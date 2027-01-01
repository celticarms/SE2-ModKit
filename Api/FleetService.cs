namespace SE2ML;

public sealed record ReservePolicy(long TankId,double Threshold,double Speed)
{
    public bool ShouldReturn(double percent)
    {
        if(TankId<0 || !(Threshold is >0 and <=100) || !(Speed is >0 and <=2) || !(percent is >=0 and <=100))
            throw new ArgumentException("Use a 0–100 percent reading, positive reserve and speed up to 2 m/s.");
        return percent<=Threshold;
    }
}
