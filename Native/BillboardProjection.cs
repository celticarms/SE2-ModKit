using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

// Project in double precision before converting to screen pixels. Clip against
// the camera near plane and viewport so geometry behind the player cannot flip.
internal readonly struct BillboardProjection
{
    private readonly MatrixD toClip;
    private readonly double halfWidth,halfHeight,near,scale;
    private readonly record struct Vertex(double X,double Y,double W)
    {
        internal double Side(int plane,double near) => plane switch
        {
            0=>W-near,1=>W+X,2=>W-X,3=>W+Y,_=>W-Y
        };
        internal Vertex Toward(Vertex other,double t) =>
            new(X+(other.X-X)*t,Y+(other.Y-Y)*t,W+(other.W-W)*t);
    }

    private static MatrixD Matrix(CameraMatrix m) =>
        new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
            m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);

    internal BillboardProjection(CameraInfo camera)
    {
        halfWidth=camera.Width*.5;
        halfHeight=camera.Height*.5;
        near=Math.Max(.00001,camera.NearPlane);
        scale=halfHeight*Math.Abs(camera.Projection.M22);
        toClip=MatrixD.Invert(Matrix(camera.World))*Matrix(camera.Projection);
    }

    private Vertex Project(WorldPoint p) => new(
        p.X*toClip.M11+p.Y*toClip.M21+p.Z*toClip.M31+toClip.M41,
        p.X*toClip.M12+p.Y*toClip.M22+p.Z*toClip.M32+toClip.M42,
        p.X*toClip.M14+p.Y*toClip.M24+p.Z*toClip.M34+toClip.M44);

    internal int Clip(DrawShape shape,Span<Vector2> pixels,out float width)
    {
        ReadOnlySpan<WorldPoint> vertices=[shape.A,shape.B,shape.C,shape.D];
        int n=shape.Kind switch { DrawKind.Quad or DrawKind.ScreenQuad=>4,DrawKind.Triangle=>3,_=>2 };
        return Clip(vertices[..n],pixels,shape.Kind is DrawKind.ScreenLine or DrawKind.ScreenQuad,shape.Thickness,out width);
    }

    // Clipping a triangle against a rectangular texture run can yield seven corners.
    internal int ClipPatch(ReadOnlySpan<WorldPoint> patch,Span<Vector2> pixels) =>
        patch.Length is >=3 and <=7 ? Clip(patch,pixels,false,0,out _) : 0;

    private int Clip(ReadOnlySpan<WorldPoint> vertices,Span<Vector2> pixels,bool screen,float thickness,out float width)
    {
        width=0;
        int count=vertices.Length;
        bool line=count==2;
        if(halfWidth<=0 || halfHeight<=0 || (line && (!float.IsFinite(thickness) || thickness<=0))) return 0;
        Span<Vertex> src=stackalloc Vertex[12];
        Span<Vertex> dst=stackalloc Vertex[12];
        for(int i=0;i<count;i++)
        {
            var p=vertices[i];
            var v=screen ? new Vertex(p.X/halfWidth-1,1-p.Y/halfHeight,1) : Project(p);
            if(!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.W)) return 0;
            src[i]=v;
        }
        for(int plane=screen?1:0;plane<5;plane++)
        {
            if(line)
            {
                double a=src[0].Side(plane,near), b=src[1].Side(plane,near);
                if(a<0 && b<0) return 0;
                if((a<0)!=(b<0)) src[a<0?0:1]=src[0].Toward(src[1],a/(a-b));
                continue;
            }
            int used=0;
            var previous=src[count-1];
            double from=previous.Side(plane,near);
            for(int i=0;i<count;i++)
            {
                var current=src[i];
                double to=current.Side(plane,near);
                if((from<0)!=(to<0)) dst[used++]=previous.Toward(current,from/(from-to));
                if(to>=0) dst[used++]=current;
                previous=current;
                from=to;
            }
            if(used<3) return 0;
            count=used;
            var swap=src;
            src=dst;
            dst=swap;
        }
        for(int i=0;i<count;i++)
        {
            var v=src[i];
            float x=(float)(halfWidth*(1+v.X/v.W)),y=(float)(halfHeight*(1-v.Y/v.W));
            if(!float.IsFinite(x) || !float.IsFinite(y)) return 0;
            pixels[i]=new(x,y);
        }
        if(line)
        {
            width=(float)Math.Clamp(screen ? thickness : 2*scale*thickness/(src[0].W+src[1].W),.5,512);
            if(!float.IsFinite(width)) return 0;
        }
        return count;
    }
}
