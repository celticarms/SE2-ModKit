using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.TerminalScreen;
using Keen.Game2.Simulation.StreamedUI.Terminal;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private async Task<bool> OpenCharacterTerminal(CancellationToken token)
    {
        try
        {
            if(closed || token.IsCancellationRequested) return false;
            var scene=Session.Scene;
            if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
            if(closed || token.IsCancellationRequested || Session.IsUnloading || characterBody==null ||
                gui?.Snapshot().TerminalOpen!=false || HudCursor.Owner!=null || chatDialog!=null ||
                Session.SessionComponents.TryGet<SessionInGameUISessionComponent>() is not { } ui) return false;
            var result=await ui.OpenTerminalScreen(new InteractionInfo { InteractorEntity=characterBody },
                CharacterScreenMode.Character);
            return result.Item2!=null;
        }
        catch(Exception e) { LoaderRuntime.Log($"Terminal open unavailable: {e.Message}"); return false; }
    }
}

internal sealed class TerminalDock : IDisposable
{
    private readonly TerminalScreen screen;
    private readonly CancellationTokenSource stop=new();
    private Panel? parent;
    private StackPanel? root,body;
    private int revision;
    private long? picked,interaction;
    private Guid? selectedTab;
    private string search="";
    private bool Matches(long id) =>
        ClientAccess.Current is { Gui.TerminalOpen:true } frame &&
        frame.Session.InteractedBlockId==interaction && (interaction??picked)==id;

    internal TerminalDock(TerminalScreen view)
    {
        screen=view;
        Dispatcher.UIThread.Post(Attach,DispatcherPriority.Loaded);
    }

    private void Attach()
    {
        try
        {
            if(stop.IsCancellationRequested) return;
            parent=screen.Content as Panel ?? screen.GetVisualDescendants().OfType<Grid>().FirstOrDefault();
            if(parent==null) { LoaderRuntime.Log("Terminal has no panel host."); return; }
            root=new StackPanel { HorizontalAlignment=HorizontalAlignment.Right, VerticalAlignment=VerticalAlignment.Top,
                Margin=new Thickness(0,86,24,0),Spacing=4,ZIndex=500 };
            Grid.SetColumnSpan(root,Math.Max(1,(parent as Grid)?.ColumnDefinitions.Count??1));
            Grid.SetRowSpan(root,Math.Max(1,(parent as Grid)?.RowDefinitions.Count??1));
            body=new StackPanel { Spacing=6,Margin=new Thickness(10) };
            var drawer=new ScrollViewer { Content=body,MaxHeight=420,Width=304,IsVisible=false,
                Background=new SolidColorBrush(Color.FromArgb(245,12,31,43)) };
            var toggle=new Button { Content="SE2ML  /  Mods",HorizontalAlignment=HorizontalAlignment.Right };
            toggle.Click+=(_,_)=> { drawer.IsVisible=!drawer.IsVisible; if(drawer.IsVisible) Refresh(); };
            root.Children.Add(toggle);
            root.Children.Add(drawer);
            parent.Children.Add(root);
            LoaderRuntime.Log("Native terminal controls attached to "+parent.GetType().Name);
        }
        catch(Exception ex) { LoaderRuntime.Log("Terminal attach failed: "+ex.Message); }
    }

    private void Refresh()
    {
        if(body==null || stop.IsCancellationRequested) return;
        var version=++revision;
        body.Children.Clear();
        var settings=new Button { Content="Mod settings" };
        settings.Click+=(_,_)=>settings.Content=HudWindow.OpenDirectory() ? "Close terminal to edit" : "No available editor";
        body.Children.Add(settings);
        foreach(var entry in ModManager.Contexts().Where(m=>!m.WorldStopping.IsCancellationRequested)
            .SelectMany(m=>m.Terminal.GlobalButtons().Select(b=>(Owner:m.Id,b.Id,b.Label))).ToArray())
        {
            var button=new Button { Content=entry.Owner+" / "+entry.Label };
            button.Click+=(_,_)=>_ = RunGlobal(entry.Owner,entry.Id,button);
            body.Children.Add(button);
        }
        var reload=new Button { Content="Refresh controls" };
        reload.Click+=(_,_)=>Refresh();
        body.Children.Add(reload);
        var status=new TextBlock { Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap };
        body.Children.Add(status);
        interaction=ClientAccess.Current?.Session.InteractedBlockId;
        if(interaction==null && ClientAccess.Current?.Session is { LocalOnly:true,HasServerAuthority:true })
        {
            var input=new TextBox { Watermark="Block name, grid or ID",Text=search };
            body.Children.Add(input);
            var find=new Button { Content="Find blocks" };
            body.Children.Add(find);
            find.Click+=(_,_)=> { search=input.Text?.Trim()??""; picked=null; selectedTab=null; Refresh(); };
            if(picked==null)
            {
                var owner=ModManager.Contexts().FirstOrDefault();
                if(owner==null) return;
                var results=DeviceAccess.Current.ToArray()
                    .Where(pair=>owner.Block(pair.Key)?.CanEditProperties==true)
                    .Select(pair=>(pair.Key,Label:$"{pair.Value.Name} #{pair.Key} · {owner.GetBlock(pair.Key)?.GridName}"))
                    .Where(pair=>pair.Label.Contains(search,StringComparison.OrdinalIgnoreCase))
                    .OrderBy(pair=>pair.Key).Take(21).ToArray();
                status.Text=results.Length switch { 0=>"No editable blocks.",21=>"First 20 matches. Refine search.",_=>"Select a block" };
                foreach(var item in results.Take(20))
                {
                    var select=new Button { Content=new TextBlock { Text=item.Label,TextWrapping=TextWrapping.Wrap,MaxWidth=245 } };
                    select.Click+=(_,_)=> { picked=item.Key; Refresh(); };
                    body.Children.Add(select);
                }
                return;
            }
        }
        if((interaction??picked) is not long id)
        {
            status.Text="Open a block terminal for block controls.";
            return;
        }
        status.Text=$"Block #{id}";
        _=Load(id,version,status);
    }

    private async Task RunGlobal(string owner,Guid id,Button button)
    {
        button.IsEnabled=false;
        try
        {
            await Task.Run(()=>
            {
                stop.Token.ThrowIfCancellationRequested();
                var context=ModManager.Contexts().Single(m=>m.Id==owner);
                context.WorldStopping.ThrowIfCancellationRequested();
                context.Terminal.ClickGlobal(id);
            },stop.Token);
            LoaderRuntime.Log($"Native terminal action completed for {owner}");
        }
        catch(Exception e) { LoaderRuntime.Log("Native terminal action failed: "+e.Message); }
        finally { Dispatcher.UIThread.Post(()=>button.IsEnabled=true); }
    }

    private async Task Load(long id,int version,TextBlock status)
    {
        try
        {
            var rows=await Task.Run(()=>TerminalService.Describe(id),stop.Token);
            await Dispatcher.UIThread.InvokeAsync(()=>
            {
                if(body==null || stop.IsCancellationRequested || revision!=version) return;
                if(!Matches(id)) return;
                var target=ModManager.Contexts().FirstOrDefault()?.Block(id);
                if(target==null) { status.Text="Block unavailable"; return; }
                var device=target.Context.GetDevice(id);
                status.Text=$"{device?.Name} #{id} · {target.Info.GridName}";
                LoaderRuntime.Log($"Terminal block {id} editable={target.CanEditProperties} controls={rows.Length}");
                var tabs=rows.Where(r=>r.Tab!=null).DistinctBy(r=>r.Id).ToArray();
                if(!tabs.Any(t=>t.Id==selectedTab)) selectedTab=null;
                if(tabs.Length!=0)
                {
                    var strip=new WrapPanel();
                    void Tab(Guid? key,string label)
                    {
                        var button=new Button { Content=label,IsEnabled=selectedTab!=key,MaxWidth=258 };
                        button.Click+=(_,_)=> { selectedTab=key; Refresh(); };
                        strip.Children.Add(button);
                    }
                    Tab(null,"Block");
                    foreach(var tab in tabs) Tab(tab.Id,tab.Owner+" / "+tab.Tab);
                    body.Children.Add(strip);
                }
                if(selectedTab==null && device!=null && target.CanEditProperties)
                {
                    var name=new TextBox { Text=device.Name,MaxLength=64 };
                    var rename=new Button { Content="Rename block" };
                    rename.Click+=(_,_)=> {
                        var value=name.Text??"";
                        _=Write(id,version,status,b=>b.TryRenameAsync(device.Name,value,stop.Token));
                    };
                    body.Children.Add(name);
                    body.Children.Add(rename);
                    var hud=new Button { Content=device.ShowOnHud?"Hide on HUD":"Show on HUD" };
                    hud.Click+=(_,_)=>_=Write(id,version,status,b=>b.TrySetHudAsync(device.ShowOnHud,!device.ShowOnHud,stop.Token));
                    body.Children.Add(hud);
                    if(device.Stockpile is bool stockpile)
                    {
                        var tank=new Button { Content=stockpile?"Stop stockpiling":"Stockpile gas" };
                        tank.Click+=(_,_)=>_=Write(id,version,status,b=>b.TrySetStockpileAsync(!stockpile,stop.Token));
                        body.Children.Add(tank);
                    }
                    if(device.Enabled is bool enabled && target.Info.HasPower)
                    {
                        var power=new Button { Content=enabled?"Turn off":"Turn on" };
                        power.Click+=(_,_)=>_=Write(id,version,status,b=>b.TrySetEnabledAsync(enabled,!enabled,stop.Token));
                        body.Children.Add(power);
                    }
                }
                foreach(var row in rows.Where(r=>selectedTab==null ? r.Tab==null : r.Id==selectedTab))
                {
                    var label=row.Owner+" / "+row.Label;
                    void Add(Button button,Func<TerminalEdit> read)
                    {
                        button.IsEnabled=row.Field?.Enabled!=false;
                        button.Click+=(_,_)=>_ = Apply(id,row,read(),version,status);
                        body.Children.Add(button);
                    }
                    if(row.Kind=="button") Add(new Button { Content=label },()=>new());
                    else if(row.Kind=="toggle") Add(new Button { Content=label+(row.Value==0?"  [Off]":"  [On]") },()=>new(row.Value==0?1:0));
                    else if(row.Kind=="slider")
                    {
                        body.Children.Add(new TextBlock { Text=label,Foreground=Brushes.White });
                        var slider=new Slider { Minimum=row.Min,Maximum=row.Max,Value=row.Value };
                        body.Children.Add(slider);
                        Add(new Button { Content="Apply" },()=>new((int)Math.Round(slider.Value)));
                    }
                    else if(row.Kind=="text")
                    {
                        var field=new TextBox { Text=row.Field?.Text };
                        body.Children.Add(field);
                        Add(new Button { Content=label },()=>new(Text:field.Text));
                    }
                    else if(row.Kind=="choice" && row.Field is { } choice)
                    {
                        var options=new ComboBox { ItemsSource=choice.Choices.Select(c=>c.Label).ToArray(),
                            SelectedIndex=choice.Value,IsEnabled=choice.Enabled };
                        body.Children.Add(options);
                        Add(new Button { Content=label },()=>new(options.SelectedIndex));
                    }
                    else if(row.Kind=="list" && row.Field is { } list)
                    {
                        var options=new ListBox { ItemsSource=list.Choices.Select(c=>c.Label).ToArray(),
                            MaxHeight=Math.Clamp(list.Rows,1,8)*40,IsEnabled=list.Enabled,
                            SelectionMode=list.Multiple?SelectionMode.Multiple:SelectionMode.Single };
                        body.Children.Add(options);
                        foreach(var index in list.Selected) options.Selection.Select(index);
                        Add(new Button { Content=label },()=>new(Selected:[..options.Selection.SelectedIndexes]));
                    }
                    else if(row.Kind=="label") body.Children.Add(new TextBlock { Text=label,Foreground=Brushes.White });
                }
            });
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { if(!stop.IsCancellationRequested) LoaderRuntime.Log("Terminal controls failed: "+ex.Message); }
    }

    private async Task Write(long id,int version,TextBlock status,Func<Block,Task<bool>> edit)
    {
        if(body==null || stop.IsCancellationRequested || revision!=version || !Matches(id)) return;
        body.IsEnabled=false;
        try
        {
            var block=ModManager.Contexts().FirstOrDefault()?.Block(id);
            if(block==null || !await edit(block)) status.Text="Edit refused. Refresh and check access.";
            else
            {
                LoaderRuntime.Log($"Terminal property verified for block {id}");
                if(!stop.IsCancellationRequested && revision==version) Refresh();
            }
        }
        catch(Exception e) { status.Text=e.Message; }
        finally { if(body!=null) body.IsEnabled=true; }
    }

    private async Task Apply(long id,TerminalRow row,TerminalEdit edit,int version,TextBlock status)
    {
        if(stop.IsCancellationRequested || version!=revision || body==null) return;
        body.IsEnabled=false;
        var token=stop.Token;
        try
        {
            await Task.Run(()=>
            {
                if(!Matches(id) || (interaction==null && ModManager.Contexts().FirstOrDefault()?.Block(id)?.CanEditProperties!=true))
                    throw new InvalidOperationException("Terminal target changed.");
                return TerminalService.Apply(id,row,edit,token);
            },token);
            Dispatcher.UIThread.Post(()=> { if(!token.IsCancellationRequested && revision==version) Refresh(); });
        }
        catch(Exception e) { Dispatcher.UIThread.Post(()=>status.Text=e.Message); }
        finally { Dispatcher.UIThread.Post(()=> { if(body!=null) body.IsEnabled=true; }); }
    }

    public void Dispose()
    {
        stop.Cancel();
        Dispatcher.UIThread.Post(()=> { if(root!=null) parent?.Children.Remove(root); body=root=null; parent=null; });
    }
}
