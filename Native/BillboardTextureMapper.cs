using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

// The UI contract exposes arbitrary solid contours but only rectangular image blits.
// Clip a polygon against runs of equal texels in *world* space before projection.
// This also works for sloped quads and near-plane intersections.
internal static class BillboardTextureMapper
{
    internal const int FrameBudget=16384;
    private const int PerShape=4096;
    internal delegate void Fill(ReadOnlySpan<Vector2> polygon,HudColor color);

    private readonly record struct Corner(WorldPoint Point,double U,double V)
    {
        internal Corner(WorldPoint point,TextureUv uv) : this(point,uv.U,uv.V) { }
        internal Corner Toward(Corner other,double t)
        {
            var a=Point;
            var b=other.Point;
            return new(new WorldPoint(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t,a.Z+(b.Z-a.Z)*t),
                U+(other.U-U)*t,V+(other.V-V)*t);
        }
    }

    private static HudColor Tint(HudColor sample,HudColor tint)
    {
        static byte Multiply(byte x,byte y) => (byte)((x*y+127)/255);
        return new(Multiply(sample.R,tint.R),Multiply(sample.G,tint.G),
            Multiply(sample.B,tint.B),Multiply(sample.A,tint.A));
    }

    private static int Trim(ReadOnlySpan<Corner> input,Span<Corner> output,bool vertical,double edge,bool lower)
    {
        if(input.IsEmpty) return 0;
        var prev=input[^1];
        double a=(vertical ? prev.V : prev.U)-edge;
        int n=0;
        foreach(var point in input)
        {
            double b=(vertical ? point.V : point.U)-edge;
            if((a>0 && b<0) || (a<0 && b>0)) output[n++]=prev.Toward(point,a/(a-b));
            if(lower ? b>=0 : b<=0) output[n++]=point;
            prev=point;
            a=b;
        }
        return n;
    }

    private static int Cell(double uv,int size) =>
        Math.Min(size-1,(int)(Math.Clamp(uv,0,1)*size));
    private static int End(double uv,int size,int first) =>
        Math.Max(first+1,(int)Math.Ceiling(Math.Clamp(uv,0,1)*size));

    internal static void Draw(in BillboardProjection projection,in DrawShape shape,ref int budget,Fill fill)
    {
        if(shape.Texture is not { } texture || budget<=0 || shape.Color.A==0 ||
            shape.Kind is not (DrawKind.Triangle or DrawKind.Quad)) return;
        Span<Vector2> pixels=stackalloc Vector2[12];
        int visible=projection.Clip(shape,pixels,out _);
        if(visible<3) return;

        var a=shape.UvA;
        var c=shape.UvC;
        bool quad=shape.Kind==DrawKind.Quad;
        var b=quad ? new TextureUv(c.U,a.V) : shape.UvB;
        Span<Corner> polygon=stackalloc Corner[4];
        polygon[0]=new(shape.A,a);
        polygon[1]=new(shape.B,b);
        polygon[2]=new(shape.C,c);
        polygon[3]=new(shape.D,a.U,c.V);
        if(!quad) polygon=polygon[..3];
        double u0=double.PositiveInfinity,v0=u0,u1=double.NegativeInfinity,v1=u1;
        foreach(var p in polygon)
        {
            if(!double.IsFinite(p.U) || !double.IsFinite(p.V)) return;
            u0=Math.Min(u0,p.U);
            u1=Math.Max(u1,p.U);
            v0=Math.Min(v0,p.V);
            v1=Math.Max(v1,p.V);
        }

        // Nearest-neighbor sampling with edge clamping. Only visit the selected atlas cells.
        int x0=Cell(u0,texture.Width),x1=End(u1,texture.Width,x0);
        int y0=Cell(v0,texture.Height),y1=End(v1,texture.Height,y0);
        int capacity=Math.Min(budget,PerShape);
        int stepX=1,stepY=1;
        int countX=x1-x0,countY=y1-y0;
        while(countX*countY>capacity)
        {
            if(countX>=countY) { stepX*=2; countX=(countX+1)/2; }
            else { stepY*=2; countY=(countY+1)/2; }
        }
        budget-=countX*countY;
        Span<Corner> scratch=stackalloc Corner[8];
        Span<Corner> row=stackalloc Corner[8];
        Span<Corner> run=stackalloc Corner[8];
        Span<WorldPoint> patch=stackalloc WorldPoint[7];
        for(int y=y0;y<y1;y+=stepY)
        {
            int endY=Math.Min(y1,y+stepY);
            int sy=(y+endY)/2;
            int n=Trim(polygon,scratch,true,y==y0 ? v0 : (double)y/texture.Height,true);
            int rows=Trim(scratch[..n],row,true,endY==y1 ? v1 : (double)endY/texture.Height,false);
            if(rows<3) continue;
            int x=x0;
            while(x<x1)
            {
                int left=x;
                var sample=texture.At((x+Math.Min(x+stepX,x1))/2,sy);
                x+=stepX;
                while(x<x1 && texture.At((x+Math.Min(x+stepX,x1))/2,sy)==sample) x+=stepX;
                if(sample.A==0) continue;
                var color=Tint(sample,shape.Color);
                if(color.A==0) continue;
                int columns=Trim(row[..rows],scratch,false,left==x0 ? u0 : (double)left/texture.Width,true);
                n=Trim(scratch[..columns],run,false,x>=x1 ? u1 : (double)x/texture.Width,false);
                if(n<3 || n>patch.Length) continue;
                for(int i=0;i<n;i++) patch[i]=run[i].Point;
                int count=projection.ClipPatch(patch[..n],pixels);
                if(count>=3) fill(pixels[..count],color);
            }
        }
    }
}
