using System.Numerics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// A local Blender process resolves FBX transforms, triangles and UVs. Keep drawing independent of Blender.
internal sealed class FbxMesh
{
    private readonly record struct Texture(int Width,int Height,int[] Pixels)
    {
        public int Sample(Vector2 uv,float shade){
            int x=Math.Clamp((int)((uv.X-MathF.Floor(uv.X))*Width),0,Width-1);
            int y=Math.Clamp((int)((uv.Y-MathF.Floor(uv.Y))*Height),0,Height-1);
            int rgb=Pixels[x+y*Width];
            int Channel(int n)=>(int)(((rgb>>n)&255)*shade)<<n;
            return unchecked((int)0xff000000)|Channel(0)|Channel(8)|Channel(16);
        }
    }
    private readonly record struct Vertex(Vector3 Position,Vector2 Uv);
    private readonly record struct Triangle(Vertex A,Vertex B,Vertex C,Texture Map);
    private readonly List<Triangle> triangles=[];
    internal readonly Vector3 Size;
    internal FbxMesh(string file){
        using var r=new BinaryReader(File.OpenRead(file));
        int n=r.ReadInt32();
        if(n is <1 or >256)throw new InvalidDataException("Too many materials");
        Texture[] textures=new Texture[n];
        for(int i=0;i<n;i++){
            int w=r.ReadInt32(),h=r.ReadInt32();
            if(w is <1 or >512 || h is <1 or >512)throw new InvalidDataException("Invalid texture size");
            var data=new int[w*h];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
            textures[i]=new(w,h,data);
        }
        Vector3 size=default;
        Vertex Read(){
            var v=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
            size=Vector3.Max(size,Vector3.Abs(v)*2);
            return new(v,new(r.ReadSingle(),r.ReadSingle()));
        }
        while(r.BaseStream.Position<r.BaseStream.Length){
            if(triangles.Count>=250000)throw new InvalidDataException("Preview limit is 250,000 triangles.");
            var map=textures[r.ReadInt32()];
            triangles.Add(new(Read(),Read(),Read(),map));
        }
        Size=size;
        if(!float.IsFinite(size.Length())||size.Length()<.001f)throw new InvalidDataException("Empty mesh");
    }

    internal void Draw(Graphics g,int w,int h,Vector3 right,Vector3 up,Vector3 eye,float pixels,Vector3 offset=default){
        var rgba=new int[w*h];var depth=new float[w*h];Array.Fill(depth,float.NegativeInfinity);
        Vector3 Project(Vector3 p)=>new(w*.5f+pixels*Vector3.Dot(p+offset,right),h*.5f-pixels*Vector3.Dot(p+offset,up),Vector3.Dot(p,eye));
        foreach(var t in triangles){
            var a=Project(t.A.Position);var b=Project(t.B.Position);var c=Project(t.C.Position);
            var ab=b-a;var ac=c-a;
            float det=ab.X*ac.Y-ac.X*ab.Y;
            if(MathF.Abs(det)<.001f)continue;
            var lo=Vector3.Min(a,Vector3.Min(b,c));var hi=Vector3.Max(a,Vector3.Max(b,c));
            var normal=Vector3.Normalize(Vector3.Cross(t.B.Position-t.A.Position,t.C.Position-t.A.Position));
            float shade=.42f+.58f*MathF.Abs(Vector3.Dot(normal,Vector3.Normalize(eye+up*.6f-right*.4f)));
            for(int y=Math.Max(0,(int)lo.Y);y<=Math.Min(h-1,hi.Y);y++)
            for(int x=Math.Max(0,(int)lo.X);x<=Math.Min(w-1,hi.X);x++){
                float dx=x+.5f-a.X,dy=y+.5f-a.Y;
                float u=(dx*ac.Y-dy*ac.X)/det,v=(ab.X*dy-ab.Y*dx)/det;
                if(u<0||v<0||u+v>1)continue;
                int i=y*w+x;float z=a.Z+u*ab.Z+v*ac.Z;
                if(z<=depth[i])continue;
                depth[i]=z;rgba[i]=t.Map.Sample(t.A.Uv*(1-u-v)+t.B.Uv*u+t.C.Uv*v,shade);
            }
        }
        using var bmp=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        var bits=bmp.LockBits(new(0,0,w,h),ImageLockMode.WriteOnly,bmp.PixelFormat);
        try{Marshal.Copy(rgba,0,bits.Scan0,rgba.Length);}finally{bmp.UnlockBits(bits);}
        g.DrawImageUnscaled(bmp,-w/2,-h/2);
    }
}
