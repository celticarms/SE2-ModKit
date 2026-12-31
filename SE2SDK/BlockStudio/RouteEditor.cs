using SE2ML;
using System.Text.Json;
using System.Drawing.Drawing2D;

internal sealed class RouteEditor : Form
{
    readonly List<MachineWaypoint> points=[];
    readonly ListBox list=new(){Bounds=new(550,67,230,260),IntegralHeight=false};
    readonly PictureBox plot=new(){Bounds=new(20,67,510,336),BackColor=Color.FromArgb(18,32,46)};
    readonly Color mint=Color.FromArgb(77,219,191);
    readonly Rectangle chart=new(50,18,430,270);
    bool dragging;
    public MachineWaypoint[] Route=>points.ToArray();

    public RouteEditor(MachineWaypoint[] initial)
    {
        Text="Machinery editor   /   LiftRotor";
        ClientSize=new(802,526);
        FormBorderStyle=FormBorderStyle.FixedDialog;
        StartPosition=FormStartPosition.CenterParent;
        MaximizeBox=false;
        BackColor=Color.FromArgb(11,21,33);
        ForeColor=Color.WhiteSmoke;
        Font=new Font("Segoe UI",10);
        Controls.Add(new Label{Text="Lift height (m)   /   Click to add a target. Drag a point to adjust it.",Bounds=new(20,20,545,30)});
        Controls.Add(new Label{Text="Sequence   ·   up to 16 targets",Bounds=new(550,20,235,32),ForeColor=mint});
        list.BackColor=plot.BackColor;
        list.ForeColor=mint;
        Controls.AddRange([plot,list]);
        Button ActionButton(string label,int x,int y,int w,Action action){
            var b=new Button{Text=label,Bounds=new(x,y,w,36),FlatStyle=FlatStyle.Flat};
            b.Click+=(_,_)=>{try{action();}catch(Exception ex){MessageBox.Show(this,ex.Message,"Route");}};
            Controls.Add(b);
            return b;
        }
        ActionButton("Earlier",550,335,109,()=>Shift(-1));
        ActionButton("Later",670,335,110,()=>Shift(1));
        ActionButton("Remove",550,380,109,()=>{int i=list.SelectedIndex;if(i>=0){points.RemoveAt(i);RefreshList(i);}});
        ActionButton("Clear",670,380,110,()=>{points.Clear();RefreshList(-1);});
        ActionButton("Open JSON",20,468,128,()=>{
            using var file=new OpenFileDialog{Filter="Route|*.json"};
            if(file.ShowDialog(this)==DialogResult.OK)LoadRoute(File.ReadAllText(file.FileName));
        });
        ActionButton("Save JSON",158,468,128,()=>{
            if(points.Count==0)throw new InvalidOperationException("Add a target first.");
            using var file=new SaveFileDialog{Filter="Route|*.json",FileName="Route.json"};
            if(file.ShowDialog(this)==DialogResult.OK)File.WriteAllText(file.FileName,JsonSerializer.Serialize(Route));
        });
        ActionButton("Cancel",525,468,110,()=>DialogResult=DialogResult.Cancel);
        ActionButton("Apply route",650,468,130,()=>DialogResult=DialogResult.OK).ForeColor=mint;
        Controls.Add(new Label{Text="Apply to a LiftRotor fault test. Empty route restores the default move.",Bounds=new(20,423,755,35)});
        points.AddRange(initial);
        list.SelectedIndexChanged+=(_,_)=>plot.Invalidate();
        plot.Paint+=(_,e)=>Draw(e.Graphics);
        plot.MouseDown+=(_,e)=>{
            if(e.Button!=MouseButtons.Left||!chart.Contains(e.Location))return;
            int i=points.FindIndex(p=>Math.Abs(Pixel(p).X-e.X)<10 && Math.Abs(Pixel(p).Y-e.Y)<10);
            if(i<0){
                if(points.Count>=16)return;
                i=points.Count;
                points.Add(FromPixel(e.Location));
                RefreshList(i);
            }
            list.SelectedIndex=i;
            dragging=true;
        };
        plot.MouseMove+=(_,e)=>{
            if(!dragging || e.Button!=MouseButtons.Left || list.SelectedIndex<0)return;
            int i=list.SelectedIndex;
            points[i]=FromPixel(e.Location);
            RefreshList(i);
        };
        plot.MouseUp+=(_,_)=>dragging=false;
        RefreshList(0);
    }

    void Shift(int delta){
        int i=list.SelectedIndex,j=i+delta;
        if(i<0||j<0||j>=points.Count)return;
        (points[i],points[j])=(points[j],points[i]);
        RefreshList(j);
    }
    void RefreshList(int index){
        list.Items.Clear();
        foreach(var p in points){
            var pose=p.Resolve(4);
            list.Items.Add($"{list.Items.Count+1:00}     {pose.Height:F2} m     {pose.Angle*180/Math.PI:F0}°");
        }
        list.SelectedIndex=Math.Min(index,points.Count-1);
        plot.Invalidate();
    }
    void LoadRoute(string json){
        var items=JsonSerializer.Deserialize<MachineWaypoint[]>(json);
        if(items is not {Length:>=1 and <=16})throw new InvalidDataException("Expected 1–16 points");
        foreach(var point in items)
            if(point==null||Math.Abs(point.Resolve(4).Angle)>Math.PI/2)throw new InvalidDataException("Use ±90° and 0–4 m.");
        points.Clear();points.AddRange(items);RefreshList(0);
    }
    MachineWaypoint FromPixel(Point p){
        double angle=Math.Round(Math.Clamp((p.X-chart.Left)*180d/chart.Width-90,-90,90))*Math.PI/180;
        double h=Math.Round(Math.Clamp((chart.Bottom-p.Y)*4d/chart.Height,0,4)*20)/20;
        return new(Math.Cos(angle),h,Math.Sin(angle));
    }
    Point Pixel(MachineWaypoint p)=>new(chart.Left+(int)Math.Round((p.Resolve(4).Angle/Math.PI+.5)*chart.Width),
        chart.Bottom-(int)Math.Round(p.Height*chart.Height/4));
    void Draw(Graphics g){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var grid=new Pen(Color.FromArgb(54,78,94));
        using var path=new Pen(mint,2);
        for(int i=0;i<=4;i++){
            int y=chart.Bottom-i*chart.Height/4;
            g.DrawLine(grid,chart.Left,y,chart.Right,y);
            g.DrawString($"{i}",Font,Brushes.White,18,y-10);
            int x=chart.Left+i*chart.Width/4;
            g.DrawLine(grid,x,chart.Top,x,chart.Bottom);
            g.DrawString($"{i*45-90}°",Font,Brushes.White,x-15,chart.Bottom+9);
        }
        Point prev=Pixel(new(1,0,0));
        for(int i=0;i<points.Count;i++){
            Point p=Pixel(points[i]);
            g.DrawLine(path,prev,p);
            g.FillEllipse(i==list.SelectedIndex?Brushes.Gold:Brushes.White,p.X-10,p.Y-10,20,20);
            g.DrawString((i+1).ToString(),Font,Brushes.Black,p.X-(i<9?5:9),p.Y-10);
            prev=p;
        }
    }
    internal static void Check(string? output){
        using var editor=new RouteEditor([]);
        foreach(var p in new[]{new Point(313,254),new Point(229,221)})editor.points.Add(editor.FromPixel(p));
        editor.RefreshList(0);
        editor.Shift(1);editor.Shift(-1);
        var json=JsonSerializer.Serialize(editor.Route);
        editor.LoadRoute(json);
        if(editor.Route.Length!=2 || editor.Route[0].Height!=.5 || editor.Route[1].Height!=1)throw new InvalidDataException("Route roundtrip");
        using var image=new Bitmap(510,336);
        using var g=Graphics.FromImage(image);
        editor.Draw(g);
        if(output!=null)File.WriteAllText(output,json);
    }
}
