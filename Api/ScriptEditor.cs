namespace SE2ML;

public sealed partial class HudWindow
{
    internal CodeView? ScriptEditor {get; init;}
    internal sealed class CodeView(ScriptStation station)
    {
        private string text=station.Document.Source.ReplaceLineEndings("\n"),argument="",status="Edit with arrows and Enter. Run saves valid code.";
        private BlockLanguage language=station.Document.Language;
        private int caret,variable;
        private readonly HashSet<int> breaks=[];
        private ScriptDebugSession? debug;
        private CancellationTokenSource? runStop;
        internal void CancelRun()
        {
            try{runStop?.Cancel();}catch(ObjectDisposedException){}
        }
        private Task<ScriptResult>? pending;
        private bool tracking;
        private Task<ScriptFrame[]>? preview;
        private ScriptFrame[] frames=[];
        private int step;
        private (string,BlockLanguage,string) draft;
        private bool input,failed;
        private static readonly string[] Languages=["C#","JavaScript","Python","F#"];
        internal void Paint(HudCanvas ui,HudWindow window,string? entered,bool interactive)
        {
            var f=ui.Frame;
            if(!station.Program.Allowed || f.Pressed(27)){window.Close();return;}
            float w=Math.Min(900,f.Gui.Width-24),x=(f.Gui.Width-w)/2;
            int rows=Math.Clamp((f.Gui.Height-246)/26,2,18),cols=Math.Clamp((int)((w-90)/16),14,72);
            float h=rows*26+216,y=(f.Gui.Height-h)/2,bottom=y+h;
            bool Click(HudRect r)=>f.Pressed(MouseButtons.Left) && r.Contains(f.Mouse.X,f.Mouse.Y);
            bool Key(float offset,float width,string label)
            {
                HudRect r=new(x+offset,y+12,width,36);
                ui.Fill(r,r.Contains(f.Mouse.X,f.Mouse.Y)?Hover:Ink);
                ui.Label(new(r.X+9,r.Y+7),label,Aqua,.63f);
                return Click(r);
            }
            ui.Panel(new(x,y,w,h),Aqua);
            if(!interactive && w>764)ui.Label(new(x+446,y+19),"Read only - focus game",new(255,194,110),.6f);
            if(Key(w-100,86,"Close")){window.Close();return;}
            bool live=pending is {IsCompleted:false};
            if(live && debug==null && Key(14,112,"Abort"))CancelRun();
            if(live && debug!=null)
            {
                if(Key(14,114,"Resume"))debug.Resume();
                if(Key(136,90,"Step"))debug.Resume(true);
                if(Key(234,96,"Abort"))debug.Abort();
                if(Key(338,125,"Inspect"))variable++;
                if(debug.Paused is {} pause)
                {
                    var pair=pause.Variables.ElementAt(variable%pause.Variables.Count);
                    status=$"Paused L{pause.Line} | {pair.Key} = {pair.Value}".Replace('\n',' ');
                    caret=text.Split('\n').Take(pause.Line-1).Sum(row=>row.Length+1);
                }
                else status="Running...";
            }
            if(!live && Key(14,136,Languages[(int)language]+" >"))
            {
                language=(BlockLanguage)(((int)language+1)%Languages.Length);
                status="Language changed. Source retained.";failed=false;
            }
            bool check=!live && Key(158,94,"Check"),save=!live && Key(260,82,"Save"),run=!live && Key(350,76,"Run");
            bool repeat=!live && interactive && w>650 && Key(434,112,station.Scheduled?"Stop":"5s loop");
            bool watch=!live && interactive && w>770 && !station.Scheduled && Key(554,112,"Watch");
            if(draft!=(text,language,argument))frames=[];
            bool advance=!live && interactive && w>=846 && Key(674,68,frames.Length>0?"Next":"Dbg");
            if(advance && preview==null && frames.Length==0)
            {
                draft=(text,language,argument);
                preview=station.PreviewAsync(text,language,argument);
                status="Dry run...";advance=false;
            }
            if(preview is {IsCompleted:true} trace)
            {
                preview=null;
                if(trace.IsCompletedSuccessfully && draft==(text,language,argument))
                {frames=trace.Result;step=0;advance=true;}
                else status=trace.Exception?.GetBaseException().Message??"Draft changed.";
            }
            if(advance && step<frames.Length)
            {
                var frame=frames[step++];
                status=$"#{step} L{frame.Line} {frame.Detail}".Replace('\n',' ');
                if(frame.Line>0){input=false;caret=text.Split('\n').Take(frame.Line-1).Sum(row=>row.Length+1);}
                if(step==frames.Length)frames=[];
            }
            if(tracking && !station.Scheduled)
            {
                tracking=false;failed=station.LastError!=null;status=station.LastError??"Schedule stopped.";
            }
            if(pending is {IsCompleted:true} done)
            {
                pending=null;
                Interlocked.Exchange(ref runStop,null)?.Dispose();
                if(done.IsCompletedSuccessfully)
                {
                    var result=done.Result;
                    status=$"{result.Steps} steps | "+result.Output.Replace("\n"," / ");
                }
                else {failed=true;status=done.Exception?.GetBaseException().Message??"Cancelled.";}
            }
            if(repeat && station.Scheduled){station.StopSchedule();status="Stopped.";tracking=false;}
            else if((check || save || run || repeat || watch) && pending==null)
            {
                try
                {
                    failed=false;
                    if(check){BlockScript.Compile(text,language);status="Compiled successfully.";}
                    else
                    {
                        station.Install(text,language);status="Saved.";
                        tracking=false;
                        if(watch)
                        {
                            var sources=argument.Split(',').Select(pair=>{
                                if(pair.Split(' ',StringSplitOptions.RemoveEmptyEntries) is not [var eventName,var rawId] ||
                                   !Enum.TryParse<ScriptEvent>(eventName,true,out var kind) || !long.TryParse(rawId,out var id))
                                    throw new ArgumentException("Use Timer 123, Message 456");
                                return new ScriptListener(kind,id);
                            }).ToArray();
                            station.ListenMany(sources);tracking=true;status=$"Watching {sources.Length} sources.";
                        }
                        else if(repeat){station.Schedule(TimeSpan.FromSeconds(5),argument);tracking=true;status="Running every 5 seconds.";}
                        else if(run)
                        {
                            frames=[];variable=0;
                            runStop=new();
                            debug=breaks.Count==0?null:station.Debug(breaks,argument,runStop.Token);
                            pending=debug?.Completion??station.RunAsync(argument,runStop.Token);
                            status="Running...";
                        }
                    }
                }
                catch(Exception e)
                {
                    failed=true;status=e.Message;
                    if(e is BlockScriptError err)
                    {
                        input=false;
                        caret=Math.Min(text.Length,text.Split('\n').Take(err.Line-1).Sum(s=>s.Length+1)+err.Column-1);
                    }
                }
            }
            HudRect arg=new(x+16,bottom-146,w-32,32);
            if(!live)
            {
                if(Click(arg))input=true;
                if(f.Pressed(9))input=!input;
                string typed=new((entered??"").Where(c=>!char.IsControl(c)).ToArray());
                if(input)
                {
                    if(f.Pressed(8) && argument.Length>0)argument=argument[..^1];
                    if(argument.Length+typed.Length<=BlockScript.MaxText)argument+=typed;
                    if(f.Pressed(13))input=false;
                }
                else
                {
                    if(f.Pressed(37) && caret>0)caret--;
                    if(f.Pressed(39) && caret<text.Length)caret++;
                    int start=text[..caret].LastIndexOf('\n')+1,end=text.IndexOf('\n',caret);
                    if(end<0)end=text.Length;
                    if(f.Pressed(36))caret=start;
                    else if(f.Pressed(35))caret=end;
                    else if(f.Pressed(38) && start>0)caret=Math.Min(start-1,text[..(start-1)].LastIndexOf('\n')+1+caret-start);
                    else if(f.Pressed(40) && end<text.Length)caret=end+1+Math.Min(caret-start,text[(end+1)..].Split('\n')[0].Length);
                    if(f.Pressed(8) && caret>0)text=text.Remove(--caret,1);
                    if(f.Pressed(46) && caret<text.Length)text=text.Remove(caret,1);
                    if(f.Pressed(13))typed+="\n";
                    if(text.Length+typed.Length<=BlockScript.MaxSource){text=text.Insert(caret,typed);caret+=typed.Length;}
                    else {failed=true;status="Source exceeds 4096 characters.";}
                }
            }
            string[] lines=text.Split('\n');
            int line=text[..caret].Count(c=>c=='\n'),column=caret-text[..caret].LastIndexOf('\n')-1;
            int first=Math.Clamp(line-rows/2,0,Math.Max(0,lines.Length-rows));
            for(int i=first;i<Math.Min(lines.Length,first+rows);i++)
            {
                float top=y+58+(i-first)*26;
                HudRect row=new(x+16,top,w-32,26);
                string value=lines[i];
                int left=0;
                if(i==line && !input)
                {
                    ui.Fill(row,Hover);
                    left=Math.Max(0,column-cols+2);
                    value=value.Insert(column,"|");
                }
                ui.Label(new(x+22,top+2),(breaks.Contains(i+1)?"*":"")+(i+1).ToString(),Aqua,.57f);
                ui.Label(new(x+72,top+2),Short(value[left..],cols),HudColor.White,.61f);
                if(!live && Click(row) && f.Mouse.X<x+70){if(!breaks.Remove(i+1) && breaks.Count<64)breaks.Add(i+1);}
                else if(!live && Click(row))
                {
                    input=false;
                    caret=lines.Take(i).Sum(s=>s.Length+1)+lines[i].Length;
                }
            }
            ui.Fill(arg,input?Hover:Ink);
            ui.Label(new(x+24,arg.Y+4),"Argument   "+argument[Math.Max(0,argument.Length-cols+12)..]+(input?"|":""),Aqua,.6f);
            ui.Label(new(x+22,bottom-103),Short("Storage   "+station.Document.Storage.Replace('\n',' '),cols),HudColor.White,.58f);
            ui.Label(new(x+22,bottom-72),Short(status,Math.Max(cols,(int)((w-52)/15))),failed?new(255,162,110):Aqua,.62f);
            ui.Label(new(x+22,bottom-38),$"Block {station.Program.BlockId}    Ln {line+1}  Col {column+1}    {text.Length}/4096    Tab: argument",HudColor.White,.53f);
        }
    }
}
