using System.Numerics;
using System.Drawing.Drawing2D;
using System.Text.Json;

internal sealed partial class Preview : Control
{
    public int Stage=2, Selected;
    internal Vector3? ToolAnchor;
    internal FbxMesh? Mesh,ToolMesh;
    internal bool Convex,Compound,AnchorEdit,Animating;
    internal string Joint="";
    internal Vector3 HeadSize,HeadShift;
    internal float HeadInset,Phase,Range,ShaftWidth,PortWidth;
    internal float Span=>float.IsFinite(Range) && Range>0?Math.Min(Range,360):Joint switch{
        "Piston"=>Math.Min(15,SizeM.Y*3),"Hinge"=>180,_=>360
    };
    internal bool HeadCompound;
    internal float[][] HeadBoxes=[];
    private bool HasHead=>!Editing && !BoxEdit && Joint is ("Hinge" or "Piston" or "Rotor") &&
        HeadSize.X is >=.5f and <=10 && HeadSize.Y is >=.5f and <=10 && HeadSize.Z is >=.5f and <=10 &&
        HeadInset is >=0 and <=.12f;
    internal float Travel;
    internal float[][] Shapes=[];
    internal int[] Critical=[3];
    internal sealed record Port(Vector2 UV,float Width);
    internal int Slot;
    internal readonly List<Port>[] Ports=Enumerable.Range(0,6).Select(i=>new List<Port>{
        new(i<2?new(0,-1.25f):i<4?new(1.25f,-1.25f):new(0,1.25f),1.5f)
    }).ToArray();
    internal Action<Vector3>? AnchorMoved;
    public bool Gold=true, Editing, Collision=true;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Vector3 SizeM {get;set;}=new(2.5f,5,5);
    public float Inset=.01f;
    public static readonly string[] Faces=["Front","Back","Left","Right","Top","Bottom"];
    public Action? Changed;
    private float yaw=.65f,pitch=.36f,zoom=1;
    private Point last;
    private float Pixels=>.88f*Math.Min(Width,Height)*zoom/(HasHead?SizeM.Length()+HeadSize.Length()+(Joint=="Piston"?Span:0):SizeM.Length());
    private Vector3 Normal(int i)=>i switch{0=>-Vector3.UnitZ,1=>Vector3.UnitZ,2=>-Vector3.UnitX,3=>Vector3.UnitX,4=>Vector3.UnitY,_=>-Vector3.UnitY};
    private Vector3 U(int i)=>i is 2 or 3 ? Vector3.UnitZ:Vector3.UnitX;
    private Vector3 V(int i)=>i>=4?Vector3.UnitZ:Vector3.UnitY;
    private Vector3 Center(int i,Vector3 dims)=>Normal(i)*dims*.5f;

    internal bool TryAdd(int i,float size=1.5f){
        Vector2 bounds=new(Vector3.Dot(SizeM,U(i))*.5f-size/2,Vector3.Dot(SizeM,V(i))*.5f-size/2);
        for(float y=bounds.Y;y>=-bounds.Y;y-=.25f)
        for(float x=-bounds.X;x<=bounds.X;x+=.25f){
            if(Ports[i].Any(p=>Math.Abs(x-p.UV.X)<(size+p.Width)/2 && Math.Abs(y-p.UV.Y)<(size+p.Width)/2))continue;
            Ports[i].Add(new(new(x,y),size));return true;
        }
        return false;
    }
    public void Fit()
    {
        for(int i=0;i<6;i++)for(int j=0;j<Ports[i].Count;j++){
            var size=Ports[i][j].Width;
            Vector2 bounds=new(Vector3.Dot(SizeM,U(i))*.5f-size/2,Vector3.Dot(SizeM,V(i))*.5f-size/2);
            Ports[i][j]=new(Vector2.Clamp(Ports[i][j].UV,-bounds,bounds),size);
        }
        Invalidate();
    }
    public string ExportLayout(string mounts,float AssemblyAt,int[] Critical,float DamageTilt,float[][] Shapes)=>JsonSerializer.Serialize(new{
        Width=SizeM.X,Height=SizeM.Y,Depth=SizeM.Z,Inset,Mounts=mounts,Tool=ToolAnchor is Vector3 tool?new[]{tool.X,tool.Y,tool.Z}:null,
        Collider=Compound?"Compound":Convex?"Convex":"Box",AssemblyAt,Critical,DamageTilt,Shapes,
        PortList=Ports.SelectMany((list,i)=>list.Select(p=>new{Face=Faces[i],U=p.UV.X,V=p.UV.Y,Size=p.Width})).ToArray()});
    public Preview(){
        DoubleBuffered=true;BackColor=Color.FromArgb(18,32,45);
        MouseWheel+=(_,e)=>{zoom=Math.Clamp(zoom+Math.Sign(e.Delta)*.1f,.6f,2.5f);Invalidate();};
        MouseDown+=(_,e)=>{last=e.Location;Focus();if(BoxEdit)DragBox(e.Location,false);else if(Editing)MovePort(e.Location);};
        MouseMove+=(_,e)=>{
            if(e.Button!=MouseButtons.Left)return;
            if(BoxEdit)DragBox(e.Location,true);else if(Editing)MovePort(e.Location);
            else{yaw+=(e.X-last.X)*.012f;pitch=Math.Clamp(pitch+(e.Y-last.Y)*.012f,-1.55f,1.55f);Invalidate();}
            last=e.Location;
        };
    }
    internal void MovePort(Point p){
        float Snap(float n)=>MathF.Round(n/Pixels*4)/4;
        if(AnchorEdit){
            var prior=ToolAnchor??new Vector3(0,0,-.9345878f*SizeM.Z/5);
            var u=U(Selected);var v=V(Selected);
            var position=prior+u*(Snap(p.X-Width/2)-Vector3.Dot(prior,u))+v*(Snap(Height/2-p.Y)-Vector3.Dot(prior,v));
            AnchorMoved?.Invoke(Vector3.Clamp(position,-SizeM/2,SizeM/2));return;
        }
        if(Ports[Selected].ElementAtOrDefault(Slot) is not Port port)return;
        Ports[Selected][Slot]=new(new(Snap(p.X-Width/2),Snap(Height/2-p.Y)),port.Width);Fit();Changed?.Invoke();
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(Width/2,Height/2);
        float c=MathF.Cos(yaw),s=MathF.Sin(yaw),a=MathF.Cos(pitch),b=MathF.Sin(pitch);
        var right=Editing||BoxEdit?U(Selected):new Vector3(c,0,s);
        var up=Editing||BoxEdit?V(Selected):new Vector3(-b*s,a,b*c);
        var eye=Editing||BoxEdit?Normal(Selected):new Vector3(a*s,b,-a*c);
        var origin=HasHead?Vector3.UnitY*(HeadSize.Y+(Joint=="Piston"?Span:0))/2:Vector3.Zero;
        PointF P(Vector3 p)=>new(Pixels*Vector3.Dot(right,p-origin),-Pixels*Vector3.Dot(up,p-origin));
        using var grid=new Pen(Color.FromArgb(31,51,66));
        for(int i=-40;i<=40;i++){float f=i*Pixels*.5f;g.DrawLine(grid,f,-250,f,250);g.DrawLine(grid,-250,f,250,f);}
        List<(float depth,PointF[] points,Color color)> faces=[];
        void Box(Vector3 pos,Vector3 size,Color color,Pen? pen=null,bool head=false){
            var rotation=head?Joint switch{
                "Hinge"=>Quaternion.CreateFromAxisAngle(Vector3.UnitZ,Phase*Span*MathF.PI/180),
                "Rotor"=>Quaternion.CreateFromAxisAngle(Vector3.UnitY,Phase*Span*MathF.PI/180),
                _=>Quaternion.Identity
            }:Quaternion.Identity;
            Vector3 Rotate(Vector3 v)=>Vector3.Transform(v,rotation);
            if(head){
                var edge=Joint=="Hinge"?Vector3.UnitX:Vector3.Zero;
                var pivot=Vector3.UnitY*(SizeM.Y/2+(Joint=="Piston"?Span*Phase:0))-edge*SizeM.X/2;
                pos=pivot+Rotate(pos+HeadShift+Vector3.UnitY*HeadSize.Y/2+edge*HeadSize.X/2);
            }
            for(int i=0;i<6;i++){
                float light=Vector3.Dot(Rotate(Normal(i)),eye);
                if(light<.001f && pen==null)continue;
                var mid=pos+Rotate(Center(i,size));var r=Rotate(U(i)*size*.5f);var t=Rotate(V(i)*size*.5f);
                PointF[] points=[P(mid-r-t),P(mid+r-t),P(mid+r+t),P(mid-r+t)];
                if(pen!=null)g.DrawPolygon(pen,points);
                else faces.Add((Vector3.Dot(mid,eye),points,ControlPaint.Dark(color,.55f*(1-light))));
            }
        }
        var shell=Color.LightSteelBlue;var dark=Color.SlateGray;var trim=Gold?Color.Orange:Color.Silver;
        var ratio=SizeM/new Vector3(2.5f,5,5);
        void Part(Vector3 p,Vector3 d,Color col)=>Box(p*ratio,d*ratio,col);
        foreach(int side in new[]{-1,1}){
            Part(new(0,side*2.33f,0),new(2.46f,.32f,4.97f),dark);
            foreach(int end in new[]{-1,1})Part(new(side*1.07f,0,end*2.3f),new(.32f,4.42f,.32f),shell);
            if(Stage>0){
                Part(new(side*.62f,1.53f,0),new(.93f,1.05f,4.2f),shell);
                Part(new(0,side*.42f-.4f,0),new(2.16f,.29f,4.28f),trim);
            }
            if(Stage>=2){
                Part(new(side*1.15f,-1.53f,0),new(.16f,1.13f,4.2f),dark);
                for(int i=0;i<4;i++)if(Stage==2||i==0||(i==3&&Stage==3))
                    Part(new(side*1.15f,1.08f,-1.54f+i*1.03f),new(.16f,1.86f,.96f),shell);
            }
        }
        if(Mesh!=null){
            Mesh.Draw(g,Width,Height,right,up,eye,Pixels*SizeM.Length()/Mesh.Size.Length());
            return;
        }
        if(HasHead){
            if(Joint=="Piston" && Phase>0){
                float width=ShaftWidth>0 && ShaftWidth<=8?ShaftWidth:Math.Min(1.5f,.68f*Math.Min(SizeM.X,SizeM.Z));
                for(int index=0;index<4;index++){
                    float from=Span*index/4,to=Math.Min(Phase*Span,Span*(index+1)/4);
                    if(to<=from)break;
                    float w=width*(1-.14f*index);
                    Box(Vector3.UnitY*(SizeM.Y/2+(from+to)/2),new(w,to-from,w),index%2==0?dark:shell);
                }
            }
            if(PortWidth>0){
                Box(Vector3.UnitY*(-SizeM.Y/2),new(PortWidth,.05f,PortWidth),Color.Gold);
                Box(Vector3.UnitY*(HeadSize.Y/2),new(PortWidth,.05f,PortWidth),Color.Gold,null,true);
            }
            Box(Vector3.Zero,HeadSize,Color.CadetBlue,null,true);
            Box(new(0,HeadSize.Y*.4f,0),HeadSize*new Vector3(1.01f,.08f,1.01f),trim,null,true);
        }
        if(Animating && ToolMesh==null)Box((ToolAnchor??new Vector3(0,0,-.9345878f*SizeM.Z/5))+Vector3.UnitZ*Travel,new(.6f,.5f,.65f),Color.HotPink);
        foreach(var f in faces.OrderBy(f=>f.depth)){
            using var brush=new SolidBrush(f.color);g.FillPolygon(brush,f.points);g.DrawPolygon(Pens.Black,f.points);
        }
        using var line=new Pen(Color.Aquamarine,1.4f){DashStyle=DashStyle.Dash};
        if(Collision){
            var size=SizeM-new Vector3(2*Inset);
            if(Stage==4&&!BoxEdit){
                size.Y/=5;
                for(int i=0;i<5;i++){
                    line.Color=Critical.Contains(i+1)?Color.Coral:Color.Aquamarine;
                    Box(new(0,(i-2)*size.Y,0),size,default,line);
                }
            }else if(!Compound)Box(Vector3.Zero,size,default,line);
            else{
                var shapes=Shapes.Length>0?Shapes:ShellBoxes();
                for(int j=0;j<shapes.Length;j++){
                    var shape=shapes[j];
                    bool active=BoxEdit && Shapes.Length>0 && j==ActiveBox;
                    line.Color=active?Color.Gold:Color.Aquamarine;
                    line.Width=active?3:1;
                    Box(new(shape[0],shape[1],shape[2]),new(shape[3],shape[4],shape[5]),default,line);
                }
            }
        }
        if(HasHead){
            if(Collision){
                line.Color=Color.Gold;
                if(HeadCompound){
                    foreach(var box in HeadBoxes.Length==0?ShellBoxes(HeadSize,HeadInset):HeadBoxes)
                        Box(new(box[0],box[1],box[2]),new(box[3],box[4],box[5]),default,line,true);
                }else Box(Vector3.Zero,HeadSize-new Vector3(2*HeadInset),default,line,true);
            }
            return;
        }
        if(BoxEdit)return;
        void DrawAnchor(){if(ToolAnchor!=null||AnchorEdit||Animating){
            var anchor=(ToolAnchor??new Vector3(0,0,-.9345878f*SizeM.Z/5))+Vector3.UnitZ*Travel;
            var pin=P(anchor);
            g.FillEllipse(Brushes.HotPink,pin.X-5,pin.Y-5,10,10);
            g.DrawEllipse(Pens.White,pin.X-6,pin.Y-6,12,12); }
        }
        for(int i=0;i<6;i++){
            if(Vector3.Dot(eye,Normal(i))<.01f)continue;
            for(int slot=0;slot<Ports[i].Count;slot++){
            var uv=Ports[i][slot].UV;float radius=Ports[i][slot].Width/2;
            var p=Center(i,SizeM)+U(i)*uv.X+V(i)*uv.Y;var r=U(i)*radius;var t=V(i)*radius;
            PointF[] pts=[P(p-r-t),P(p+r-t),P(p+r+t),P(p-r+t)];
            using var border=new Pen(i==Selected && slot==Slot?Color.Aquamarine:trim,3);
            g.FillPolygon(Brushes.MidnightBlue,pts);g.DrawPolygon(border,pts);
            var center=P(p);g.FillEllipse(Brushes.White,center.X-3,center.Y-3,6,6);
        }
        }
        if(Animating && ToolMesh!=null){
            var offset=(ToolAnchor??new Vector3(0,0,-.9345878f*SizeM.Z/5))+Vector3.UnitZ*Travel;
            ToolMesh.Draw(g,Width,Height,right,up,eye,Pixels,offset);
        }
        DrawAnchor();
    }
}
