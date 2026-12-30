namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Show the registered editors on the game HUD. Returns false if empty or busy.</summary>
    public bool OpenModSettings() => World!=null && HudWindow.OpenDirectory();
}

public sealed partial class HudWindow
{
    private sealed class CheckRow(string label,bool value,Action<bool> changed):Row(label)
    {
        internal bool Value=value;
        internal readonly Action<bool> Changed=changed;
    }

    private sealed class Page(string name)
    {
        internal readonly string Name=name;
        internal readonly List<Row> Rows=[];
        internal int Offset;
        internal Func<(InventoryKey Left,InventoryKey Right)>? Transfer;
        internal readonly EditRow Search=new("Search","",_=>{});
        internal int Sort=-1,LeftOffset,RightOffset;
        internal bool Reverse;
        internal IReadOnlyList<string[]>? Source;
        internal IReadOnlyList<string[]> Result=[];
        internal string[]? Headers;
        internal Func<IReadOnlyList<string[]>>? Read;
    }

    private readonly List<Page> pages=[new("")];
    private int selectedPage,directoryOffset;
    private volatile bool directory;
    private static readonly object Gate=new();
    private static volatile HudWindow[] editors=[];

    public HudWindow RegisterSettings()
    {
        lock(Gate)
        {
            ObjectDisposedException.ThrowIf(disposed!=0,this);
            if(!editors.Contains(this))
                editors=editors.Append(this).OrderBy(w=>w.api.Id,StringComparer.OrdinalIgnoreCase).ThenBy(w=>w.title).ToArray();
        }
        return this;
    }

    internal static bool OpenDirectory()
    {
        lock(Gate)
        {
            if(editors.Length==0 || HudCursor.Owner!=null) return false;
            return editors[0].Open(true);
        }
    }

    public HudWindow Tab(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if(IsOpen || pages.Count>=4) throw new InvalidOperationException("Configure up to four tabs before opening.");
        var page=new Page(Short(name,12));
        if(pages[0] is {Name:"",Rows.Count:0,Read:null,Transfer:null}) pages[0]=page;
        else
        {
            if(pages[0].Name=="") throw new InvalidOperationException("Declare the first tab before adding controls.");
            pages.Add(page);
        }
        return this;
    }

    public HudWindow Checkbox(string label,bool value,Action<bool> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        return Add(new CheckRow(Short(label,12),value,changed));
    }

    /// <summary>Use a dedicated page. Supply a stable snapshot for the duration of this frame.</summary>
    public HudWindow Table(IReadOnlyList<string> columns,Func<IReadOnlyList<string[]>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if(columns.Count is <1 or >4) throw new ArgumentOutOfRangeException(nameof(columns));
        var page=pages[^1];
        if(IsOpen || page.Rows.Count!=0 || page.Read!=null || page.Transfer!=null) throw new InvalidOperationException("Use an empty tab for a table.");
        page.Headers=columns.ToArray();
        page.Read=read;
        return this;
    }

    /// <summary>Read-only stack display. Publish a new list when contents change.</summary>
    public HudWindow Inventory(Func<IReadOnlyList<InventoryItemSnapshot>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        IReadOnlyList<InventoryItemSnapshot>? last=null;
        string[][] cells=[];
        return Table(["Item","Amount","Mass kg"],()=>
        {
            var items=read();
            if(!ReferenceEquals(last,items))
            {
                cells=items.Select(i=>new[]{string.IsNullOrWhiteSpace(i.Name)?i.Subtype:i.Name,
                    i.Amount.ToString("0.###"),(i.Amount*i.MassPerUnit).ToString("0.##")}).ToArray();
                last=items;
            }
            return cells;
        });
    }

    private void PaintTable(HudCanvas ui,Page page,IReadOnlyList<string[]> cells,float x,float top,int visible)
    {
        var headers=page.Headers!;
        float width=(this.width-40)/headers.Length;
        for(int i=-1;i<visible && i+page.Offset<cells.Count;i++)
        {
            var values=i<0 ? headers : cells[page.Offset+i];
            float y=top+(i+1)*36;
            ui.Fill(new(x+14,y,this.width-40,34),i<0 ? Hover : i%2==0 ? Ink : new HudColor(22,49,62));
            for(int c=0;c<Math.Min(headers.Length,values.Length);c++)
            {
                var full=(values[c]??"")+(i<0 && page.Sort==c ? page.Reverse?" v":" ^":"");
                var text=Short(full,(int)(width/11)-1);
                float left=x+14+c*width;
                ui.Label(new(left+7,y+5),text,i<0 ? Aqua : HudColor.White,.52f);
                if(text!=full && new HudRect(left,y,width,34).Contains(ui.Frame.Mouse.X,ui.Frame.Mouse.Y))
                    ui.Label(new(x+18,top+(visible+1)*36),Short(full,37),Aqua,.5f);
            }
        }
        if(cells.Count==0) ui.Label(new(x+24,top+48),"No items",HudColor.White,.6f);
    }

    private void Scroll(HudCanvas ui,ref int offset,int count,int visible,float x,float top,float height,bool click)
    {
        int limit=Math.Max(0,count-visible);
        offset=Math.Clamp(offset,0,limit);
        if(limit==0) return;
        var mouse=ui.Frame.Mouse;
        var track=new HudRect(x+width-20,top,18,height);
        if(!resizing && !dragging && active is not RangeRow && new HudRect(x,top,width,height).Contains(mouse.X,mouse.Y))
        {
            int before=offset;
            if(click && track.Contains(mouse.X,mouse.Y))
                offset=(int)MathF.Round(limit*((mouse.Y-top)/height));
            else offset=Math.Clamp(offset-Math.Sign(mouse.WheelDelta),0,limit);
            if(before!=offset) active=null;
        }
        float thumb=Math.Max(16,height*visible/count);
        ui.Fill(track,Ink);
        ui.Fill(new(track.X+4,top+(height-thumb)*offset/limit,10,thumb),Aqua);
    }
}
