using SE2ML;
using System.Drawing.Drawing2D;
using System.Text.Json;

internal sealed class NodeEditor:Form
{
    static readonly string[] actions=["Loaded","Reach","Home","Halt"];
    readonly List<ControlNode> nodes=[];
    readonly PictureBox canvas=new(){Bounds=new(18,80,864,400),BackColor=Color.FromArgb(14,26,39)};
    readonly Label hint=new(){Bounds=new(20,492,860,50)};
    readonly Color mint=Color.FromArgb(77,219,191);
    int start,selected=-1,output=-1;
    bool yes,drag;
    Point origin;
    public ControlGraph? Graph=>nodes.Count==0?null:new(start,nodes.ToArray());
    public NodeEditor(ControlGraph? graph){
        Text="Block Studio   /   LiftRotor logic";
        ClientSize=new(900,672);
        FormBorderStyle=FormBorderStyle.FixedDialog;
        StartPosition=FormStartPosition.CenterParent;
        MaximizeBox=false;
        BackColor=Color.FromArgb(23,39,54);
        ForeColor=Color.WhiteSmoke;
        Font=new Font("Segoe UI",10);
        Controls.AddRange([canvas,hint]);
        void ButtonAt(string text,int x,int y,int w,Action click){
            var b=new Button{Text=text,Bounds=new(x,y,w,36),FlatStyle=FlatStyle.Flat};
            b.Click+=(_,_)=>{try{click();canvas.Invalidate();}catch(Exception e){hint.Text=e.Message;}};
            Controls.Add(b);
        }
        var key=new TextBox{Bounds=new(18,610,180,32),MaxLength=48,Text="ArmPick"};
        var value=new TextBox{Bounds=new(210,610,226,32),MaxLength=128,Text="6,3"};
        Controls.AddRange([key,value]);
        void Custom(bool edit){
            string name=key.Text.Trim();
            if(!NodeLibrary.ValidName(name)||actions.Contains(name))throw new ArgumentException("Use a distinct custom action ID.");
            if(edit){
                int i=nodes.FindIndex(n=>n.Id==selected);
                if(i<0)throw new InvalidOperationException("Select a card first.");
                nodes[i]=nodes[i] with{Action=name,Argument=value.Text};
            }else{
                if(nodes.Count>=64)throw new InvalidOperationException("Maximum 64 nodes");
                int id=checked(nodes.Select(n=>n.Id).DefaultIfEmpty(0).Max()+1);
                if(nodes.Count==0)start=id;
                selected=id;
                nodes.Add(new(id,name,290,160){Argument=value.Text});
            }
        }
        ButtonAt("+ Custom",450,606,126,()=>Custom(false));
        ButtonAt("Edit selected",585,606,140,()=>Custom(true));
        ButtonAt("Arm demo",735,606,147,()=>ArmDemo("ArmPick"));
        ButtonAt("Transfer",453,550,140,()=>ArmDemo("ArmTransfer"));
        int x=18;
        foreach(var action in actions){
            ButtonAt("+ "+action,x,20,110,()=>{
                if(nodes.Count>=64)return;
                int id=nodes.Select(n=>n.Id).DefaultIfEmpty(0).Max()+1;
                if(nodes.Count==0)start=id;
                selected=id;
                nodes.Add(new(id,action,35+nodes.Count%4*206,30+nodes.Count/4%4*94));
            });
            x+=119;
        }
        ButtonAt("Set start",500,20,115,()=>{if(selected>=0)start=selected;});
        ButtonAt("Delete",626,20,110,()=>{
            nodes.RemoveAll(n=>n.Id==selected);
            for(int i=0;i<nodes.Count;i++){
                var n=nodes[i];
                nodes[i]=n with{Next=n.Next==selected?null:n.Next,Otherwise=n.Otherwise==selected?null:n.Otherwise};
            }
            if(selected==start)start=nodes.FirstOrDefault()?.Id??0;
            selected=output=-1;
        });
        ButtonAt("Default",747,20,135,()=>Reset(null));
        ButtonAt("Open JSON",18,550,132,()=>{
            using var d=new OpenFileDialog{Filter="Logic|*.json"};
            if(d.ShowDialog(this)==DialogResult.OK)Read(File.ReadAllText(d.FileName));
        });
        ButtonAt("Save JSON",160,550,132,()=>{
            var graph=Graph??throw new InvalidOperationException("Add nodes first");
            ValidateFlow(graph);
            using var d=new SaveFileDialog{Filter="Logic|*.json",FileName="ControlGraph.json"};
            if(d.ShowDialog(this)==DialogResult.OK)File.WriteAllText(d.FileName,JsonSerializer.Serialize(graph));
        });
        ButtonAt("Detach flow",305,550,130,()=>{nodes.Clear();DialogResult=DialogResult.OK;});
        ButtonAt("Cancel",610,550,117,()=>DialogResult=DialogResult.Cancel);
        ButtonAt("Apply flow",740,550,142,()=>{if(Graph is {} flow)ValidateFlow(flow);DialogResult=DialogResult.OK;});
        canvas.Paint+=(_,e)=>Draw(e.Graphics);
        canvas.MouseDown+=(_,e)=>{
            drag=false;
            var node=nodes.LastOrDefault(n=>new Rectangle(n.X-9,n.Y,168,74).Contains(e.Location));
            if(node==null){output=-1;selected=-1;Help();}
            else if(output>=0 && output!=node.Id && e.Button==MouseButtons.Left){
                Wire(output,yes,node.Id);output=-1;Help();
            }else if(e.X>=node.X+132){
                yes=e.Y<node.Y+37;
                if(e.Button==MouseButtons.Right){Wire(node.Id,yes,null);output=-1;Help();}
                else{output=node.Id;hint.Text="Select the destination node. Click empty space to cancel.";}
            }else{
                if(!actions.Contains(node.Action)){key.Text=node.Action;value.Text=node.Argument;}
                selected=node.Id;drag=true;origin=new(e.X-node.X,e.Y-node.Y);
            }
            canvas.Invalidate();
        };
        canvas.MouseMove+=(_,e)=>{
            if(!drag||e.Button!=MouseButtons.Left)return;
            int i=nodes.FindIndex(n=>n.Id==selected);
            if(i<0)return;
            nodes[i]=nodes[i] with{X=Math.Clamp(e.X-origin.X,12,700),Y=Math.Clamp(e.Y-origin.Y,5,320)};
            canvas.Invalidate();
        };
        canvas.MouseUp+=(_,_)=>drag=false;
        Reset(graph);
    }
    void Help()=>hint.Text="Drag cards to arrange. Click a green (true) or orange (false) output, then its destination. Right-click an output to disconnect. Loaded tests cargo. Reach plans to 0.6 m. Home returns to zero. Halt trips the stop.";
    static void ValidateFlow(ControlGraph graph){
        if(graph.Nodes.Any(n=>n==null||!NodeLibrary.ValidName(n.Action)||n.Argument is not {Length:<=128}))
            throw new ArgumentException("Invalid custom name or argument.");
        graph.Validate(graph.Nodes.Select(n=>n.Action));
    }
    void ArmDemo(string action)=>Reset(new(1,[new(1,"Loaded",56,158,5,4),new(2,"Reach",356,56,3),
        new(3,"Home",640,56),new(4,"Halt",356,264),new(5,action,290,160,2){Argument="6,3"}]));
    void Reset(ControlGraph? graph){
        graph??=new(1,[new(1,"Loaded",56,158,2,4),new(2,"Reach",356,56,3),new(3,"Home",640,56),new(4,"Halt",356,264)]);
        ValidateFlow(graph);
        nodes.Clear();
        nodes.AddRange(graph.Nodes.Select(n=>n with {X=Math.Clamp(n.X,12,700),Y=Math.Clamp(n.Y,5,320)}));
        start=graph.Start;
        selected=output=-1;Help();
    }
    void Read(string text)=>Reset(JsonSerializer.Deserialize<ControlGraph>(text)??throw new InvalidDataException());
    void Wire(int id,bool pass,int? to){
        int i=nodes.FindIndex(n=>n.Id==id);
        nodes[i]=pass?nodes[i] with{Next=to}:nodes[i] with{Otherwise=to};
    }
    void Draw(Graphics g){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var green=new SolidBrush(mint);
        using var fill=new SolidBrush(Color.FromArgb(32,52,70));
        using var line=new Pen(Color.FromArgb(35,53,68));
        for(int x=12;x<canvas.Width;x+=24)for(int y=12;y<canvas.Height;y+=24)g.DrawRectangle(line,x,y,1,1);
        foreach(var n in nodes)foreach(bool pass in new[]{true,false}){
            int? dest=pass?n.Next:n.Otherwise;
            if(dest==null)continue;
            var b=nodes.Single(t=>t.Id==dest);
            using var wire=new Pen(pass?mint:Color.Orange,2){EndCap=LineCap.ArrowAnchor};
            int y=n.Y+(pass?21:54);
            g.DrawBezier(wire,n.X+150,y,n.X+220,y,b.X-70,b.Y+37,b.X,b.Y+37);
        }
        foreach(var n in nodes){
            g.FillRectangle(fill,n.X,n.Y,150,74);
            g.DrawRectangle(n.Id==selected?Pens.Gold:Pens.SlateGray,n.X,n.Y,150,74);
            g.DrawString(n.Id==start?"START":"#"+n.Id,Font,green,n.X+9,n.Y+9);
            g.DrawString(n.Action.Length<=12?n.Action:n.Action[..11]+"…",Font,Brushes.White,n.X+8,n.Y+28);
            if(n.Argument.Length>0)g.DrawString(n.Argument.Length<=12?n.Argument:n.Argument[..11]+"…",Font,green,n.X+8,n.Y+49);
            g.DrawString("T",Font,green,n.X+121,n.Y+10);
            g.DrawString("F",Font,Brushes.Orange,n.X+121,n.Y+43);
            g.FillEllipse(green,n.X+144,n.Y+15,12,12);
            g.FillEllipse(Brushes.Orange,n.X+144,n.Y+48,12,12);
        }
    }
    internal static void Check(string? file){
        using var editor=new NodeEditor(null);
        editor.Wire(1,true,null);
        editor.Wire(1,true,2);
        editor.ArmDemo("ArmTransfer");
        var json=JsonSerializer.Serialize(editor.Graph);
        editor.Read(json);
        using var bmp=new Bitmap(864,400);
        using var g=Graphics.FromImage(bmp);
        editor.Draw(g);
        if(file!=null)File.WriteAllText(file,json);
    }
}
