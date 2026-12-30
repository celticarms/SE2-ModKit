using System.Globalization;

namespace SE2ML;

public sealed partial class HudWindow
{
    public HudWindow Tooltip(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if(IsOpen || pages[^1].Rows.Count==0) throw new InvalidOperationException("Attach a tooltip after a control.");
        pages[^1].Rows[^1].Help=text;
        return this;
    }

    private static int CompareCells(string a,string b)
    {
        bool na=decimal.TryParse(a,out var left),nb=decimal.TryParse(b,out var right);
        if(na!=nb) return na ? -1 : 1;
        return na ? left.CompareTo(right) : StringComparer.OrdinalIgnoreCase.Compare(a,b);
    }

    private void Browse(HudCanvas ui,Page page,float x,float top,int slots,bool click)
    {
        var f=ui.Frame;
        var box=new HudRect(x+14,top,width-40,32);
        bool Hit(HudRect r)=>r.Contains(f.Mouse.X,f.Mouse.Y);
        if(click) active=Hit(box) ? page.Search : null;
        var search=page.Search;
        if(active==search)
        {
            var value=search.Value;
            if(f.Pressed(8) && value.Length>0) value=value[..StringInfo.ParseCombiningCharacters(value)[^1]];
            if(!string.IsNullOrEmpty(HudCursor.Text)) value=Clean(value+HudCursor.Text);
            if(f.Pressed(13)) active=null;
            if(search.Value!=value)
            {
                search.Value=value;
                page.Offset=0;
                page.Source=null;
            }
        }
        ui.Fill(box,active==search ? Hover : Ink);
        var query=new StringInfo(search.Value);
        ui.Label(new(x+21,top+4),"Search  "+(query.LengthInTextElements<=25 ? search.Value : query.SubstringByTextElements(query.LengthInTextElements-25))+
            (active==search?"|":""),Aqua,.52f);
        top+=36;
        if(click && Hit(box with {Y=top}))
        {
            int index=Math.Clamp((int)((f.Mouse.X-box.X)/box.Width*page.Headers!.Length),0,page.Headers.Length-1);
            page.Reverse=index==page.Sort && !page.Reverse;
            page.Sort=index;
            page.Offset=0;
            page.Source=null;
        }
        var cells=page.Read!();
        if(!ReferenceEquals(page.Source,cells))
        {
            IEnumerable<string[]> result=cells;
            if(search.Value.Length!=0)
                result=result.Where(row=>row.Any(v=>v?.Contains(search.Value,StringComparison.OrdinalIgnoreCase)==true));
            if(page.Sort>=0)
            {
                string Key(string[] row)=>row.ElementAtOrDefault(page.Sort)??"";
                var comparer=Comparer<string>.Create(CompareCells);
                result=page.Reverse ? result.OrderByDescending(Key,comparer) : result.OrderBy(Key,comparer);
            }
            page.Result=ReferenceEquals(result,cells)?cells:result.ToArray();
            page.Source=cells;
        }
        int visible=Math.Max(1,(slots*64-56)/36-1);
        Scroll(ui,ref page.Offset,page.Result.Count,visible,x,top,Math.Max(16,slots*64-52),click);
        PaintTable(ui,page,page.Result,x,top,visible);
    }

    private sealed record Carry(InventoryKey Source,InventoryKey Target,InventoryItemSnapshot Stack,float X,float Y);
    private Carry? carried;
    private int moving;

    /// <summary>Show two named inventories. Drop across panes to move the displayed amount by definition.</summary>
    public HudWindow InventoryTransfer(Func<(InventoryKey Left,InventoryKey Right)> pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var page=pages[^1];
        if(IsOpen || page.Rows.Count!=0 || page.Read!=null || page.Transfer!=null)
            throw new InvalidOperationException("Use an empty tab for transfers.");
        page.Transfer=pair;
        return this;
    }

    private void PaintTransfer(HudCanvas ui,Page page,float x,float top,int slots,bool click,bool down)
    {
        var (left,right)=page.Transfer!();
        var mouse=ui.Frame.Mouse;
        string? hovered=null;
        float step=(width-24)/2;
        int visible=Math.Max(1,(slots*64-74)/36);
        bool busy=Volatile.Read(ref moving)!=0;
        void Pane(float start,InventoryKey source,InventoryKey target,ref int offset)
        {
            var box=new HudRect(start,top,step-6,36+visible*36);
            bool over=box.Contains(mouse.X,mouse.Y);
            var snapshot=api.GetInventory(source);
            var items=snapshot?.Items ?? [];
            offset=Math.Clamp(offset-(over && carried==null?Math.Sign(mouse.WheelDelta):0),0,Math.Max(0,items.Length-visible));
            ui.Fill(box,over && carried?.Target==source ? Hover : Ink);
            ui.Label(new(start+6,top+6),snapshot==null ? "Unavailable" : $"#{source.BlockId} / {source.Index}",Aqua,.53f);
            for(int i=0;i<visible && offset+i<items.Length;i++)
            {
                var item=items[offset+i];
                var row=box with {Y=top+36*(i+1),Height=34};
                bool hit=row.Contains(mouse.X,mouse.Y);
                if(hit)
                {
                    ui.Fill(row,Hover);
                    hovered=Short(item.Name,25)+"  "+item.Amount.ToString("G29");
                }
                ui.Label(new(start+6,row.Y+5),Short(item.Name,Math.Max(6,(int)(step/11)-9)),HudColor.White,.5f);
                ui.Label(new(start+step-86,row.Y+5),Short(item.Amount.ToString("0.###"),7),Aqua,.5f);
                if(hit && !busy && !down && source.BlockId!=target.BlockId && ui.Frame.Pressed(MouseButtons.Right))
                {
                    var choice=new Carry(source,target,item,mouse.X,mouse.Y);
                    popup=new("",[new("Move one",()=>AskAmount(choice,Math.Min(1,item.Amount))),
                        new("Choose quantity",()=>AskAmount(choice,item.Amount))],mouse.X,mouse.Y);
                }
                if(click && hit && !busy && source.BlockId!=target.BlockId && item.Amount>0)
                    carried=new(source,target,item,mouse.X,mouse.Y);
            }
            if(items.IsEmpty && snapshot!=null) ui.Label(new(start+6,top+42),"Empty",HudColor.White,.5f);
            if(!down && over && carried is { } drag && drag.Target==source && drag.Source==target &&
                snapshot!=null && Math.Abs(mouse.X-drag.X)>5 && api.GetInventory(target)?.Items.Contains(drag.Stack)==true)
                AskAmount(drag,drag.Stack.Amount);
        }
        Pane(x+14,left,right,ref page.LeftOffset);
        Pane(x+14+step,right,left,ref page.RightOffset);
        if(!down) carried=null;
        ui.Label(new(x+18,top+slots*64-30),busy?"Moving...":carried is { } held ?
            "Drop  "+Short(held.Stack.Name,24) : hovered ?? "Drag or right-click to move",Aqua,.52f);
    }

    private async Task Move(Carry drag,decimal requested)
    {
        try
        {
            var amount=await api.TransferAsync(drag.Source,drag.Target,drag.Stack.Definition,requested).ConfigureAwait(false);
            if(!lifetime.IsCancellationRequested)
                api.ShowNotification(amount>0 ? $"Moved {amount} {drag.Stack.Name}" : "Transfer refused",
                    amount>0?NoticeKind.Success:NoticeKind.Warning);
        }
        catch(Exception e)
        {
            if(!lifetime.IsCancellationRequested) { api.Log($"Transfer failed: {e.Message}"); api.ShowNotification("Transfer failed",NoticeKind.Error); }
        }
        finally { Volatile.Write(ref moving,0); }
    }
}
