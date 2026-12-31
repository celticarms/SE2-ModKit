namespace SE2ML;

/// <summary>Animated client overlay anchored at the block face. Dispose when the leak stops.</summary>
public sealed class LeakSpray : IDisposable
{
    readonly IDisposable frames;
    readonly long start=Environment.TickCount64;
    int drawn,disposed;
    public int Frames=>Volatile.Read(ref drawn);
    public LeakSpray(Block pipe,double areaMm2)
    {
        if(!double.IsFinite(areaMm2)||areaMm2<=0)throw new ArgumentOutOfRangeException(nameof(areaMm2));
        var api=pipe.Context;
        int streams=(int)Math.Clamp(areaMm2*2,6,30);
        frames=api.OnClientFrame(frame=>{
            if(!pipe.Exists || api.GetBlock(pipe.Id) is not {Properties:{} p} b || api.GetGrid(b.GridId) is not {} grid)return;
            double x=p.Min.X-.55,y=(p.Min.Y+p.Max.Y)*.5,z=(p.Min.Z+p.Max.Z)*.5;
            double time=(Environment.TickCount64-start)*.001;
            for(int i=0;i<streams;i++){
                double t=(time*1.65+i*.61803399)%1;
                WorldPoint At(double u)=>grid.CellToWorld(x-8*u,y+u*(3+1.8*Math.Sin(i*3.7))-8*u*u,z+1.7*u*Math.Cos(i*2.4));
                api.DrawWorldLine(At(Math.Max(0,t-.09)),At(t),i%4==0?new HudColor(230,255,255):new HudColor(42,213,255,225),.045f);
            }
            Interlocked.Increment(ref drawn);
        });
    }
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)frames.Dispose();}
}
