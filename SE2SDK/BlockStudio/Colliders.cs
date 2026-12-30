using System.Globalization;
using System.Numerics;

internal sealed partial class Preview
{
    internal bool BoxEdit;
    internal int ActiveBox;
    internal Action? BoxMoved;
    private Point start;
    private float[]? initial;
    internal void DragBox(Point p,bool move){
        if(!move){
            start=p;
            initial=Shapes.ElementAtOrDefault(ActiveBox)?.ToArray();
            return;
        }
        if(initial==null||Shapes.ElementAtOrDefault(ActiveBox) is not {} box)return;
        EditBox(box,initial,Selected,(p.X-start.X)/Pixels,(start.Y-p.Y)/Pixels,(ModifierKeys&Keys.Shift)!=0);
        BoxMoved?.Invoke();
        Invalidate();
    }
    internal void EditBox(float[] box,float[] from,int face,float horizontal,float vertical,bool resize){
        void Apply(int i,float delta){
            float span=SizeM[i];
            float snap=MathF.Round(delta*20)/20;
            if(resize){
                float max=span-2*Math.Abs(from[i]);
                if(max>=.05f)box[i+3]=Math.Clamp(from[i+3]+2*snap,.05f,max);
            }else{
                float max=(span-from[i+3])/2;
                if(max>=0)box[i]=Math.Clamp(from[i]+snap,-max,max);
            }
        }
        Apply(face is 2 or 3?2:0,horizontal);
        Apply(face>=4?2:1,vertical);
    }
    internal float[][] ShellBoxes()=>ShellBoxes(SizeM,Inset);
    private static float[][] ShellBoxes(Vector3 SizeM,float Inset){
        var s=SizeM-new Vector3(2*Inset);
        List<float[]> list=[];
        foreach(int sign in new[]{-1,1}){
            list.Add([0,sign*(s.Y/2-.16f),0,s.X,.32f,s.Z]);
            foreach(int end in new[]{-1,1})
                list.Add([sign*(s.X/2-.16f),0,end*(s.Z/2-.16f),.32f,s.Y-.64f,.32f]);
        }
        list.Add([0,SizeM.Y*.23f,0,SizeM.X*.84f,SizeM.Y*.24f,SizeM.Z*.8f]);
        return list.ToArray();
    }
}

internal sealed partial class Studio
{
    private void AddColliders(){
        Tab("Boxes");
        var boxPage=page;
        var plane=new ComboBox{Bounds=new(16,16,410,32),DropDownStyle=ComboBoxStyle.DropDownList};
        plane.Items.AddRange(["Front   /   XY","Left   /   ZY","Top   /   XZ"]);plane.SelectedIndex=0;
        var list=new ListBox{Bounds=new(16,60,410,144),Font=new Font("Consolas",10)};
        var add=new Button{Bounds=new(16,216,128,38),Text="Add box"};
        var remove=new Button{Bounds=new(152,216,128,38),Text="Remove"};
        var shell=new Button{Bounds=new(288,216,138,38),Text="Use shell"};
        var info=new Label{Bounds=new(16,265,410,136)};
        page.Controls.AddRange([plane,list,add,remove,shell,info]);
        void Details(){
            var item=view.Shapes.ElementAtOrDefault(view.ActiveBox);
            info.Text=(item==null?"Add a box or start from the seven-box shell.":FormattableString.Invariant($"Centre   {item[0]:0.00}    {item[1]:0.00}    {item[2]:0.00} m\nSize       {item[3]:0.00}    {item[4]:0.00}    {item[5]:0.00} m"))+
                "\n\nChanges select Compound. Removing the last box restores the automatic shell. Drag the gold box to move. Shift + drag right or up to enlarge.";
            view.Invalidate();
        }
        void RefreshList(int index){
            list.Items.Clear();
            for(int i=0;i<view.Shapes.Length;i++)list.Items.Add($"Box {i+1:00}");
            list.SelectedIndex=Math.Clamp(index,-1,view.Shapes.Length-1);
            Details();
        }
        void Store(float[][] shapes){
            inputs["Collider"].Text="Compound";
            inputs["Shapes"].Text=string.Join(";",shapes.Select(row=>string.Join(",",row.Select(v=>v.ToString("0.######",CultureInfo.InvariantCulture)))));
            Details();
        }
        view.BoxMoved=()=>Store(view.Shapes);
        list.SelectedIndexChanged+=(_,_)=>{view.ActiveBox=list.SelectedIndex;Details();};
        plane.SelectedIndexChanged+=(_,_)=>{view.Selected=2*plane.SelectedIndex;view.Invalidate();};
        add.Click+=(_,_)=>{Store([..view.Shapes,[0,0,0,.5f,.5f,.5f]]);RefreshList(view.Shapes.Length-1);};
        remove.Click+=(_,_)=>{
            int n=view.ActiveBox;
            if(n<0)return;
            Store(view.Shapes.Where((_,i)=>i!=n).ToArray());RefreshList(n);
        };
        shell.Click+=(_,_)=>{Store(view.ShellBoxes());RefreshList(0);};
        tabs.SelectedIndexChanged+=(_,_)=>{
            if(tabs.SelectedTab==boxPage){
                view.BoxEdit=true;view.Selected=2*plane.SelectedIndex;RefreshList(0);
            }else if(view.BoxEdit){
                view.BoxEdit=false;view.Selected=((ComboBox)inputs["Face"]).SelectedIndex;
            }
            view.Invalidate();
        };
    }
}
