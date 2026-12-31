namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Read-only HUD. Publish an immutable report from the scheduler. Return null to hide.</summary>
    public IDisposable AddProductionDashboard(Func<ProductionReport?> sample)=>Dashboard(sample,null,null);

    /// <summary>Ctrl+Shift+P pauses or resumes. Ctrl+Shift+N pages through orders.</summary>
    public IDisposable AddProductionDashboard(Func<ProductionReport?> sample,Func<bool> paused,Action<bool> pause)
        =>Dashboard(sample,paused,pause);

    private IDisposable Dashboard(Func<ProductionReport?> sample,Func<bool>? paused,Action<bool>? pause)
    {
        ArgumentNullException.ThrowIfNull(sample);
        int page=0;
        return this.AddHud(ui=>{
            if(sample() is not {} report || report.Orders.IsDefaultOrEmpty) return;
            var teal=new HudColor(94,229,205);
            var amber=new HudColor(255,185,94);
            var dim=new HudColor(180,205,220);
            int pages=(report.Orders.Length+4)/5;
            page%=pages;
            int count=Math.Min(5,report.Orders.Length-page*5);
            bool interactive=paused!=null && pause!=null;
            float x=Math.Max(12,ui.Frame.Gui.Width-460),y=Math.Max(12,ui.Frame.Gui.Height*.18f);
            ui.Panel(new(x,y,428,92+count*65+(interactive?45:0)),teal);
            ui.Icon(new(x+26,y+24),HudIcon.Power,teal);
            ui.Label(new(x+48,y+10),"PRODUCTION  /  "+report.GridId,teal,.63f);
            string free=report.HeadroomMW is float mw?$"{mw:0.##} MW free":"Power unavailable";
            ui.Label(new(x+18,y+43),$"{free}   {report.ReserveMW:0.##} MW reserve",dim,.55f);
            for(int i=0;i<count;i++)
            {
                var row=report.Orders[page*5+i];
                var top=y+77+65*i;
                var color=row.Status switch {
                    "Satisfied" or "Feed" or "Queued" or "Deliver"=>teal,
                    "Busy" or "Waiting" or "PreviewFeed" or "PreviewQueue" or "PreviewDeliver"=>dim,
                    _=>amber
                };
                var name=row.Name.Length>18?row.Name[..17]+"~":row.Name;
                var label=$"{name}  {row.Stored:0.##}/{row.Target:0.##}";
                ui.Label(new(x+18,top),label,HudColor.White,Math.Min(.62f,11f/label.Length));
                ui.Label(new(x+285,top),row.Status,color,Math.Min(.52f,5.7f/row.Status.Length));
                ui.Label(new(x+18,top+24),$"Priority {row.Priority}"+(row.MachineId is long id?$"    Machine {id}":"")+
                    (row.Missing>0?$"    Short {row.Missing:0.##}":""),dim,.52f);
                ui.Progress(new(x+18,top+48,392,5),row.Target<=0?0:Math.Clamp((double)(row.Stored/row.Target),0,1),color);
            }
            if(interactive && ui.Frame.Gui.Focused && !ui.Frame.Gui.ChatOpen && !ui.Frame.Gui.TerminalOpen && HudCursor.Owner==null)
            {
                float line=y+80+count*65;
                bool held=paused!();
                if(ui.Button(new(x+16,line,190,40),held?"Resume":"Pause") ||
                    new KeyChord(80,true,true).Pressed(ui.Frame)) pause!(!held);
                if(ui.Button(new(x+220,line,192,40),$"Page {page+1}/{pages}") ||
                    new KeyChord(78,true,true).Pressed(ui.Frame)) page=(page+1)%pages;
            }
        });
    }
}
