using SE2ML;

namespace SE2ML.Tools;

internal sealed class BlockTerminal : Form
{
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft, Text = "Choose a control." };
    private readonly Button refresh = new() { Dock=DockStyle.Right, Width=110, FlatStyle=FlatStyle.Flat, Text="Refresh" };
    private readonly FlowLayoutPanel list = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
    };
    private readonly ToolTip hints=new();
    private readonly System.Windows.Forms.Timer timer=new(){ Interval=500 };
    private long revision=TerminalService.Revision;
    private readonly long id;
    private bool busy;

    internal BlockTerminal(long id, string name, TerminalRow[] rows)
    {
        this.id=id;
        Text = $"SE2ML   /   {name}   #{id}";
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(15, 23, 32);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 11);
        ClientSize = new Size(550, 460);
        Padding = new Padding(16);
        var footer=new Panel { Dock=DockStyle.Bottom,Height=38 };
        footer.Controls.Add(status);
        footer.Controls.Add(refresh);
        Controls.Add(list);
        Controls.Add(footer);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        refresh.Click+=async (_,_)=>await Run();
        // Preserve unsubmitted edits while another control requests a visual refresh.
        timer.Tick+=(_,_)=> { if(!busy && revision!=TerminalService.Revision) refresh.Text="Refresh *"; };
        timer.Start();
        Render(rows);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing) { timer.Dispose(); hints.Dispose(); }
        base.Dispose(disposing);
    }

    private async Task Run(TerminalRow? row=null, TerminalEdit? edit=null)
    {
        if(busy) return;
        busy=true;
        list.Enabled=refresh.Enabled=false;
        status.Text = "Running…";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            if(row!=null && edit!=null)
                await Task.Run(()=>TerminalService.Apply(id,row,edit,timeout.Token),timeout.Token).WaitAsync(timeout.Token);
            var version=TerminalService.Revision;
            var rows=await Task.Run(()=>TerminalService.Describe(id),timeout.Token).WaitAsync(timeout.Token);
            if(IsDisposed) return;
            revision=version;
            refresh.Text="Refresh";
            Render(rows);
            status.Text=rows.Length==0 ? "No controls available." : row==null ? "Updated." : $"Done   /   {row.Label}";
        }
        catch(Exception ex) { if(!IsDisposed) status.Text=ex.Message; }
        finally { busy=false; if(!IsDisposed) list.Enabled=refresh.Enabled=true; }
    }

    private void Render(TerminalRow[] rows)
    {
        int scroll=-list.AutoScrollPosition.Y;
        list.SuspendLayout();
        try
        {
            hints.RemoveAll();
            while(list.Controls.Count!=0) list.Controls[0].Dispose();
            foreach(var row in rows) AddRow(row);
        }
        finally { list.ResumeLayout(); }
        list.AutoScrollPosition=new Point(0,scroll);
    }

    private void AddRow(TerminalRow row)
    {
        var field=row.Field;
        var panel = new Panel { Width = 470, Height = 88, BackColor = Color.FromArgb(30, 45, 60) };
        list.Controls.Add(panel);
        if(row.Kind=="separator") { panel.Height=3; return; }
        var title=new Label { Left=12,Top=7,Width=445,AutoEllipsis=true,UseMnemonic=false, Text=$"{row.Owner}    /    {row.Label}" };
        panel.Controls.Add(title);
        if(!string.IsNullOrWhiteSpace(field?.Tooltip)) hints.SetToolTip(title,field.Tooltip);
        if(row.Kind=="label") { panel.Height=38; return; }
        panel.Enabled=field?.Enabled!=false;
        var submit = new Button { Left = 345, Top = 40, Width = 108, Height = 34,
            FlatStyle = FlatStyle.Flat, Text = row.Kind == "button" ? "Run" : "Apply" };
        panel.Controls.Add(submit);
        int value=row.Value;
        Func<TerminalEdit> read=()=>new(value);
        switch(row.Kind)
        {
            case "slider":
                var slider = new TrackBar { Left = 10, Top = 40, Width = 212, TickStyle = TickStyle.None };
                slider.SetRange(row.Min,row.Max);
                slider.Value=Math.Clamp(value,row.Min,row.Max);
                string Number()=>field?.SliderValue(value).ToString("G5") ?? value.ToString();
                var number = new Label { Left=224, Top=45, Width=118, AutoEllipsis=true,
                    Text=string.IsNullOrEmpty(field?.Text) ? Number() : field.Text };
                slider.ValueChanged+=(_,_)=> { value=slider.Value; number.Text=Number(); };
                panel.Controls.AddRange([slider,number]);
                break;
            case "toggle":
                var check=new CheckBox { Left=14,Top=43,Width=310,Checked=value!=0 };
                string Caption()=>field?.Choices.Length==2 && field.Choices[value].Label.Length>0
                    ? field.Choices[value].Label : "Enabled";
                check.Text=Caption();
                check.CheckedChanged+=(_,_)=> { value=check.Checked ? 1 : 0; check.Text=Caption(); };
                panel.Controls.Add(check);
                break;
            case "text":
                var input=new TextBox { Left=14,Top=43,Width=310,Text=field?.Text };
                read=()=>new(Text:input.Text);
                panel.Controls.Add(input);
                break;
            case "choice" when field!=null:
                var combo=new ComboBox { Left=14,Top=43,Width=310,DropDownStyle=ComboBoxStyle.DropDownList };
                foreach(var c in field.Choices) combo.Items.Add(c.Label);
                combo.SelectedIndex=(uint)value<(uint)combo.Items.Count ? value : -1;
                submit.Enabled=combo.SelectedIndex>=0;
                combo.SelectedIndexChanged+=(_,_)=>submit.Enabled=(value=combo.SelectedIndex)>=0;
                panel.Controls.Add(combo);
                break;
            case "list" when field!=null:
                var choices=new ListBox { Left=14,Top=40,Width=310,Height=24*Math.Clamp(field.Rows,1,10)+5,
                    SelectionMode=field.Multiple ? SelectionMode.MultiSimple : SelectionMode.One };
                foreach(var c in field.Choices) choices.Items.Add(c.Label);
                foreach(int i in field.Selected) if((uint)i<(uint)choices.Items.Count) choices.SetSelected(i,true);
                read=()=>new(Selected:[..choices.SelectedIndices.Cast<int>()]);
                panel.Height=Math.Max(88,choices.Bottom+12);
                panel.Controls.Add(choices);
                break;
            case "button" when !string.IsNullOrWhiteSpace(field?.Text):
                panel.Controls.Add(new Label { Left=14, Top=45, Width=310, AutoEllipsis=true, Text=field.Text });
                break;
        }
        submit.Click+=async (_,_)=>await Run(row,read());
    }
}
