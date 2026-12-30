using SE2ML;

internal sealed class CurveEditor : Control
{
    private static readonly AnimationTimeline example=AnimationTimeline.Parse("0,0,0.2;1,1,1;3,0,0.2");
    private AnimationTimeline timeline=example;
    private int selected=-1;
    private bool light;
    internal Action<string,double>? Changed;
    public CurveEditor(){
        DoubleBuffered=true;
        BackColor=Color.FromArgb(16,28,41);
        Cursor=Cursors.Cross;
    }
    internal void SetCurve(AnimationTimeline? value){
        timeline=value??example;
        Invalidate();
    }
    private float X(AnimationKey k)=>12+(Width-24)*(float)(k.Seconds/timeline.Duration);
    private static float Y(AnimationKey k,bool brightness)=>brightness?156-48*k.Light:77-48*k.Travel/5;
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        var g=e.Graphics;
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var grid=new Pen(Color.FromArgb(47,67,83));
        for(int i=0;i<=4;i++){
            int x=12+i*(Width-24)/4;
            g.DrawLine(grid,x,25,x,156);
            g.DrawString($"{timeline.Duration*i/4:0.##}s",Font,Brushes.Silver,Math.Min(x-8,Width-50),158);
        }
        foreach(bool brightness in new[]{false,true}){
            int bottom=brightness?156:77;
            using var pen=new Pen(brightness?Color.Gold:Color.Turquoise,2);
            g.DrawString(brightness?"Brightness    0 – 100%":"Travel    0 – 5 m",Font,pen.Brush,9,bottom-75);
            for(int y=bottom;y>=bottom-48;y-=24)g.DrawLine(grid,12,y,Width-12,y);
            var points=timeline.Keys.Select(k=>new PointF(X(k),Y(k,brightness))).ToArray();
            g.DrawLines(pen,points);
            foreach(var p in points)g.FillEllipse(pen.Brush,p.X-4,p.Y-4,8,8);
        }
    }
    protected override void OnMouseDown(MouseEventArgs e){
        if(e.Button is not (MouseButtons.Left or MouseButtons.Right))return;
        Edit(e.X,e.Y,e.Button==MouseButtons.Right);
        Capture=selected>=0;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        if(Capture && selected>=0 && e.Button==MouseButtons.Left)Edit(e.X,e.Y,false,true);
    }
    protected override void OnMouseCaptureChanged(EventArgs e){selected=-1;base.OnMouseCaptureChanged(e);}
    internal void Edit(int x,int y,bool remove,bool drag=false){
        var keys=timeline.Keys.ToList();
        double t=Math.Clamp((x-12d)/(Width-24),0,1)*timeline.Duration;
        if(!drag){
            light=y>=91;
            selected=keys.FindIndex(k=>Math.Abs(X(k)-x)<=6);
            if(remove){
                if(selected>0 && selected<keys.Count-1)keys.RemoveAt(selected);
                else {selected=-1;return;}
                selected=-1;
            }else if(selected<0){
                if(keys.Count>=256 || t<=0 || t>=timeline.Duration || keys.Any(k=>Math.Abs(k.Seconds-t)<.000002))return;
                selected=keys.FindIndex(k=>k.Seconds>t);
                keys.Insert(selected,timeline.Sample(t,false));
            }
        }
        if(!remove){
            if(selected<0 || selected>=keys.Count)return;
            if(selected==0 || selected==keys.Count-1 || !drag)t=keys[selected].Seconds;
            else if(t-keys[selected-1].Seconds<.000002 || keys[selected+1].Seconds-t<.000002)t=keys[selected].Seconds;
            var key=keys[selected] with {Seconds=t};
            float v=Math.Clamp(((light?156:77)-y)/48f,0,1);
            keys[selected]=light?key with {Light=v}:key with {Travel=v*5};
        }
        var text=string.Join(";",keys.Select(k=>FormattableString.Invariant($"{k.Seconds:0.##########},{k.Travel:0.########},{k.Light:0.########}")));
        Changed?.Invoke(text,t);
    }
}
