using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SE2ML;

public enum BlockLanguage { CSharp, JavaScript, Python, FSharp }
public sealed record ScriptInput(string Argument="",string Storage="",double PowerMW=0,string Grid="",string Trigger="Terminal")
{
    public long SourceId { get; init; }
    internal Action<int,string>? Trace {get;init;}
    internal ScriptDebugSession? Debug {get;init;}
    internal ScriptWorld? World { get; init; }
}
public sealed record ScriptResult(string Storage,string Output,int Steps);
public sealed class BlockScriptError(int line,int column,string message)
    : Exception($"Line {line}, column {column}: {message}")
{
    public int Line { get; }=line;
    public int Column { get; }=column;
}

/// <summary>Restricted block languages. Only generated operations below can execute. No CLR member lookup.</summary>
public sealed class BlockScript
{
    public const int MaxSource=4096, MaxText=1024, MaxSteps=4096;
    private readonly Action<State> execute;
    private BlockScript(Action<State> execute)=>this.execute=execute;
    public static BlockScript Compile(string source,BlockLanguage language=BlockLanguage.CSharp)
    {
        ArgumentNullException.ThrowIfNull(source);
        if(!Enum.IsDefined(language))throw new ArgumentOutOfRangeException(nameof(language));
        if(source.Length>MaxSource)throw new BlockScriptError(1,1,"Source exceeds 4096 characters.");
        return new(new Compiler(source.ReplaceLineEndings("\n"),language).Body(0));
    }
    public ScriptResult Run(ScriptInput input,int budget=MaxSteps,CancellationToken token=default)
    {
        if(budget is <1 or >MaxSteps)throw new ArgumentOutOfRangeException(nameof(budget));
        token.ThrowIfCancellationRequested();
        if(input.Argument.Length>MaxText || input.Storage.Length>MaxText || input.Grid.Length>MaxText ||
           input.Trigger.Length>MaxText || !double.IsFinite(input.PowerMW))throw new BlockScriptError(1,1,"Invalid input or input too long.");
        var state=new State(input,budget,token);
        execute(state);
        return new((string)state.Values["Storage"],state.Output.ToString().TrimEnd('\n'),state.Steps);
    }
    private sealed record Token(string Text,int Line,int Column)
    {
        internal BlockScriptError Error(string message)=>new(Line,Column,message);
    }
    private sealed class State(ScriptInput input,int budget,CancellationToken token)
    {
        internal int Steps;
        internal void Before(Token start)=>input.Debug?.Before(start.Line,Values,token);
        internal void Record(Token at,string label,object? value=null)
        {
            input.Trace?.Invoke(at.Line,value==null?label:label+" = "+Show(value));
        }
        internal object Invoke(Token location,object[] args)
        {
            Tick(location);
            if(location.Text=="Format")
            {
                var decimals=(double)args[1];
                if(decimals is <0 or >6 || decimals!=Math.Truncate(decimals))throw location.Error("Choose 0 to 6 decimal places.");
                return ((double)args[0]).ToString("F"+(int)decimals,CultureInfo.InvariantCulture);
            }
            if(input.World==null)throw location.Error("A live script station is required.");
            try{return input.World.Invoke(location.Text,args,location.Line,location.Column);}
            catch(Exception e) when(e is not OperationCanceledException and not BlockScriptError){throw location.Error(e.Message);}
        }
        internal readonly StringBuilder Output=new();
        internal readonly Dictionary<string,object> Values=new()
        {
            ["Storage"]=input.Storage,["Argument"]=input.Argument,["PowerMW"]=input.PowerMW,
            ["Grid"]=input.Grid,["Trigger"]=input.Trigger,["SourceId"]=(double)input.SourceId
        };
        internal void Tick(Token location)
        {
            token.ThrowIfCancellationRequested();
            if(++Steps>budget)throw location.Error("Execution limit reached.");
        }
    }
    private enum Kind { Text, Number, Bool }
    private sealed record Expr(Kind Type,Func<State,object> Eval);
    private static string Show(object value)=>Convert.ToString(value,CultureInfo.InvariantCulture)!;
    private static readonly Regex lexer=new(
        """[ \t]+|\n|//[^\n]*|\#[^\n]*|"(?:[^"\\\n]|\\["\\nt])*"|[A-Za-z_][A-Za-z_0-9]*|[0-9]+(?:\.[0-9]+)?|==|!=|>=|<=|<-|.""",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    private sealed class Compiler
    {
        private readonly List<Token> tokens=[];
        private readonly BlockLanguage lang;
        private readonly Dictionary<string,Kind> names=new()
        {
            ["Storage"]=Kind.Text,["Argument"]=Kind.Text,["Grid"]=Kind.Text,["Trigger"]=Kind.Text,["SourceId"]=Kind.Number,["PowerMW"]=Kind.Number
        };
        private int pos;
        private readonly HashSet<string> mutable=[];
        private static readonly Dictionary<string,(Kind? Result,string Parameters)> Calls=new()
        {
            ["Count"]=(Kind.Number,"s"),["Find"]=(Kind.Number,"sn"),["Name"]=(Kind.Text,"n"),
            ["Sensor"]=(Kind.Bool,"n"),["Brightness"]=(Kind.Number,"n"),["Position"]=(Kind.Number,"n"),
            ["Amount"]=(Kind.Number,"nns"),["Queued"]=(Kind.Number,"ns"),["Light"]=(null,"nn"),
            ["Send"]=(null,"ns"),["RouteClear"]=(null,"n"),["RouteAdd"]=(null,"nnnnn"),["RouteRun"]=(null,"n"),
            ["RouteReset"]=(null,"n"),["RouteCount"]=(Kind.Number,"n"),["RouteNext"]=(Kind.Number,"n"),
            ["FlyTo"]=(null,"nnnnnnnnnnn"),["FollowTerrain"]=(null,"nnnnnn"),["Land"]=(null,"nnnn"),
            ["FreightResume"]=(null,""),["DispatchResume"]=(null,""),["Dispatch"]=(null,"nnnnn"),["PostJob"]=(null,"nsnnnsnn"),
            ["JobPriority"]=(null,"nsn"),["JobCancel"]=(null,"ns"),["JobStatus"]=(Kind.Text,"ns"),["JobResolve"]=(null,"nsn"),["Unload"]=(null,"nnnnnn"),["FreightAdd"]=(null,"nnnnnnnsn"),["FreightRun"]=(null,"nn"),["FreightNext"]=(Kind.Number,"n"),
            ["FreightClear"]=(null,"n"),["FreightResolve"]=(null,"nn"),["Priority"]=(null,"nn"),["ReserveDock"]=(null,"nnn"),["ReleaseDock"]=(null,"nn"),["DockOwner"]=(Kind.Number,"n"),
            ["CargoStop"]=(null,"nnnnnnnsn"),["ScanOre"]=(null,"nn"),["OreCount"]=(Kind.Number,"n"),["OreName"]=(Kind.Text,"nn"),["OreRange"]=(Kind.Number,"nn"),
            ["Prospect"]=(null,"nn"),["TravelSite"]=(null,"nn"),["AutoRepair"]=(null,"nn"),
            ["FleetDuty"]=(null,"nn"),["DutyOff"]=(null,""),["FleetStock"]=(null,"nnsnn"),["QueueShift"]=(null,"nnnnnn"),
            ["FleetShift"]=(null,"nnnnnn"),["ResumeShift"]=(null,""),["ShiftLeft"]=(Kind.Number,"n"),["RepairSupply"]=(null,"nn"),["MineShift"]=(null,"nnnnnn"),["ShuttleCycle"]=(null,""),["ShuttleRoute"]=(null,"nnnnn"),["ShuttleMine"]=(null,"nnnn"),["ShuttleAssign"]=(null,"nnnnnsn"),["ShuttleCare"]=(null,"nnnnn"),["ShuttleReturn"]=(null,""),["ShuttleRun"]=(null,""),
            ["ShuttleResolve"]=(null,"nn"),["ShuttleReset"]=(null,"n"),["ShuttleStatus"]=(Kind.Text,"n"),
            ["MineOrder"]=(null,"nssnn"),["OreDue"]=(Kind.Number,"ns"),
            ["MineLoop"]=(null,"nnsnnnn"),["MineBuffered"]=(null,"nnnnnnnnn"),["MineFleet"]=(null,"nnnnnnnn"),["FeedBuffer"]=(null,"nnsn"),["FeedOre"]=(null,"nnn"),
            ["Excavate"]=(null,"nnsnnn"),["Mine"]=(null,"nnn"),["Refuel"]=(null,"nnnnn"),["Service"]=(null,"nnnn"),["ReserveHome"]=(null,"nnnn"),
            ["LandNear"]=(null,"nnnn"),["Traffic"]=(Kind.Bool,"n"),["Deliver"]=(null,"nnnnnnnsn"),["EnergyPercent"]=(Kind.Number,"n"),["FuelPercent"]=(Kind.Number,"n"),
            ["FuelLiters"]=(Kind.Number,"n"),["Corridor"]=(null,"nnnnnnn"),["EmergencyLand"]=(null,"n"),["DockAlign"]=(null,"nnn"),["GearLocked"]=(Kind.Bool,"n"),["GearReady"]=(Kind.Bool,"n"),
            ["GearLock"]=(null,"n"),["GearRelease"]=(null,"n"),["LandLock"]=(null,"nnnnn"),
            ["SetHome"]=(null,"nn"),["ReturnHome"]=(null,"nn"),["DockMoving"]=(null,"nnn"),["RouteResume"]=(null,""),["Align"]=(null,"nnnnnnn"),["Track"]=(null,"nnnnnnn"),
            ["Navigate"]=(null,"nnnnn"),["Brake"]=(null,"n"),["AutoDock"]=(null,"nnn"),["Gyro"]=(null,"nnnn"),["Speed"]=(Kind.Number,"n"),["InAtmosphere"]=(Kind.Bool,"n"),
            ["AirDensity"]=(Kind.Number,"n"),["HasAirSample"]=(Kind.Bool,"n"),["Altitude"]=(Kind.Number,"n"),["Planet"]=(Kind.Text,"n"),
            ["WorldX"]=(Kind.Number,"n"),["WorldY"]=(Kind.Number,"n"),["WorldZ"]=(Kind.Number,"n"),
            ["DockRange"]=(Kind.Number,"nn"),["DockRight"]=(Kind.Number,"nn"),["DockUp"]=(Kind.Number,"nn"),
            ["DockBack"]=(Kind.Number,"nn"),["Closing"]=(Kind.Number,"nn"),["Peer"]=(Kind.Number,"n"),
            ["Format"]=(Kind.Text,"nn"),["LCD"]=(null,"nns"),["Timer"]=(null,"ns"),["Delay"]=(null,"nn"),
            ["Remaining"]=(Kind.Number,"n"),["Running"]=(Kind.Bool,"n"),
            ["Airlock"]=(null,"nns"),["DoorRatio"]=(Kind.Number,"n"),
            ["Charge"]=(Kind.Number,"n"),["Stored"]=(Kind.Number,"n"),["Capacity"]=(Kind.Number,"n"),
            ["Flow"]=(Kind.Number,"n"),["BatteryMode"]=(Kind.Text,"n"),["SetMode"]=(null,"ns"),
            ["Docked"]=(Kind.Bool,"n"),["Ready"]=(Kind.Bool,"n"),["Dock"]=(null,"ns"),
            ["Parked"]=(Kind.Bool,"n"),["Dampeners"]=(Kind.Bool,"n"),["Mass"]=(Kind.Number,"n"),
            ["Override"]=(Kind.Number,"n"),["Thrust"]=(null,"nn"),["Cockpit"]=(null,"nbb"),
            ["TargetGyro"]=(Kind.Bool,"n"),["StallWarning"]=(Kind.Bool,"n"),
            ["Drive"]=(null,"nnn"),["Transfer"]=(null,"nnnnsn"),["Queue"]=(null,"nsn")
        };
        private Func<State,object> Call(Token token,string signature,int depth)
        {
            Need("(");
            var args=new List<Expr>();
            foreach(char type in signature)
            {
                if(args.Count>0)Need(",");
                var arg=Expression(1,depth+1);
                if(arg.Type!=(type=='n'?Kind.Number:type=='b'?Kind.Bool:Kind.Text))throw token.Error($"Invalid argument {args.Count+1} for {token.Text}.");
                args.Add(arg);
            }
            Need(")");
            return state=>state.Invoke(token,args.Select(a=>a.Eval(state)).ToArray());
        }
        private Token Current=>tokens[pos];
        private bool Take(string s)
        {
            if(Current.Text!=s)return false;
            ++pos;
            return true;
        }
        private void Need(string s)
        {
            if(!Take(s))throw Current.Error($"Expected '{s}'.");
        }
        private bool Lines=>lang is BlockLanguage.Python or BlockLanguage.FSharp;
        internal Compiler(string text,BlockLanguage language)
        {
            lang=language;
            int line=1,column=1;
            foreach(Match m in lexer.Matches(text))
            {
                var word=m.Value;
                if(word=="\n")
                {
                    if(Lines)tokens.Add(new("\n",line,column));
                    line++;column=1;continue;
                }
                if(word[0] is not (' ' or '\t') && !word.StartsWith(lang==BlockLanguage.Python?"#":"//",StringComparison.Ordinal))
                    tokens.Add(new(word,line,column));
                column+=word.Length;
            }
            if(Lines)Indent(line,column);
            tokens.Add(new("",line,column));
        }
        // Convert indented statement groups to the same bounded control flow as braces.
        private void Indent(int line,int column)
        {
            var source=tokens.ToArray();
            tokens.Clear();
            Stack<int> margins=new();
            margins.Push(1);
            bool pending=false;
            foreach(var group in source.Where(t=>t.Text!="\n").GroupBy(t=>t.Line))
            {
                var row=group.ToArray();
                var head=row[0];
                if(row.Any(t=>t.Text is "{" or "}"))throw head.Error("Indent the body using spaces.");
                if(pending)
                {
                    if(head.Column<=margins.Peek())throw head.Error("Expected an indented body.");
                    margins.Push(head.Column);
                }
                while(head.Column<margins.Peek()){margins.Pop();tokens.Add(head with {Text="}"});}
                if(head.Column!=margins.Peek())throw head.Error("Unexpected indentation.");
                pending=head.Text is "while" or "if" or "else";
                if(pending)
                {
                    string end=lang==BlockLanguage.Python?":":head.Text switch {"if"=>"then","while"=>"do",_=>"else"};
                    if(row[^1].Text!=end || head.Text=="else" && row.Length!=(lang==BlockLanguage.Python?2:1))
                        throw head.Error($"Expected {end}.");
                    tokens.Add(head);
                    if(head.Text!="else")
                    {
                        tokens.Add(head with {Text="("});
                        tokens.AddRange(row[1..^1]);
                        tokens.Add(row[^1] with {Text=")"});
                    }
                    tokens.Add(row[^1] with {Text="{"});
                }
                else
                {
                    tokens.AddRange(row);
                    tokens.Add(new("\n",head.Line,row[^1].Column+row[^1].Text.Length));
                }
            }
            if(pending)throw new BlockScriptError(line,column,"Expected an indented body.");
            while(margins.Count>1){margins.Pop();tokens.Add(new("}",line,column));}
        }
        internal Action<State> Body(int depth)
        {
            if(depth>12)throw Current.Error("Too many nested blocks.");
            List<Action<State>> code=[];
            // Declarations are confined to the top level.
            while(Current.Text is not ("" or "}"))
            {
                if(Take("\n"))continue;
                var start=Current;
                if(start.Text!="while")code.Add(s=>s.Before(start));
                if(Take("if") || Take("while"))
                {
                    Need("(");
                    var test=Expression();
                    if(test.Type!=Kind.Bool)throw start.Error("Expected a boolean condition.");
                    Need(")");Need("{");
                    var yes=Body(depth+1);
                    if(start.Text=="while")
                        code.Add(s=>{while(true){s.Before(start);if(!(bool)test.Eval(s))break;s.Tick(start);s.Record(start,"while");yes(s);}});
                    else
                    {
                        Action<State>? no=null;
                        if(Take("else")){Need("{");no=Body(depth+1);}
                        code.Add(s=>{s.Tick(start);var branch=(bool)test.Eval(s);s.Record(start,"if",branch);if(branch)yes(s);else no?.Invoke(s);});
                    }
                    continue;
                }
                bool print=lang switch
                {
                    BlockLanguage.JavaScript=>Take("console") && RequireLog(),
                    BlockLanguage.Python=>Take("print"),
                    BlockLanguage.FSharp=>Take("printfn"),
                    _=>Take("Echo")
                };
                if(!print && Calls.TryGetValue(start.Text,out var cmd) && cmd.Result==null)
                {
                    pos++;terms=0;
                    var apply=Call(start,cmd.Parameters,0);
                    code.Add(s=>{apply(s);s.Record(start,"Preview "+start.Text);});
                }
                else if(print)
                {
                    if(lang!=BlockLanguage.FSharp)Need("(");
                    else Need("\"%s\"");
                    var value=Expression();
                    if(lang==BlockLanguage.FSharp && value.Type!=Kind.Text)throw start.Error("Expected text.");
                    if(lang!=BlockLanguage.FSharp)Need(")");
                    code.Add(s=>{
                        s.Tick(start);
                        var text=Show(value.Eval(s));
                        if(s.Output.Length+text.Length+1>MaxText)throw start.Error("Output limit reached.");
                        s.Record(start,"Output",text);
                        s.Output.Append(text).Append('\n');
                    });
                }
                else
                {
                    bool declare=lang switch
                    {
                        BlockLanguage.CSharp=>Take("var")||Take("string")||Take("double")||Take("bool"),
                        BlockLanguage.JavaScript or BlockLanguage.FSharp=>Take("let"),
                        _=>!names.ContainsKey(start.Text)
                    };
                    bool writable=declare && lang==BlockLanguage.FSharp && Take("mutable");
                    string name=Current.Text;
                    if(writable)mutable.Add(name);
                    if(Calls.ContainsKey(name))throw Current.Error("Reserved function name.");
                    if(name.Length==0 || !(char.IsAsciiLetter(name[0]) || name[0]=='_') ||
                       name is "true" or "false" or "True" or "False")throw Current.Error("Expected a variable.");
                    pos++;
                    if(declare && (depth>0 || names.ContainsKey(name) || names.Count>=38))
                        throw start.Error("Declare up to 32 distinct variables at top level.");
                    if(!declare && (!names.ContainsKey(name) || name is "Grid" or "PowerMW" or "Argument" or "Trigger" or "SourceId" ||
                        (lang==BlockLanguage.FSharp && name!="Storage" && !mutable.Contains(name))))throw start.Error("Unknown or read-only variable.");
                    Need(!declare && lang==BlockLanguage.FSharp?"<-":"=");
                    var value=Expression();
                    if(!declare && names[name]!=value.Type || lang==BlockLanguage.CSharp &&
                       (start.Text=="string" && value.Type!=Kind.Text || start.Text=="bool" && value.Type!=Kind.Bool ||
                        start.Text=="double" && value.Type!=Kind.Number))throw start.Error("Assignment type mismatch.");
                    names[name]=value.Type;
                    code.Add(s=>{s.Tick(start);s.Values[name]=value.Eval(s);s.Record(start,name,s.Values[name]);});
                }
                if(!Lines)Need(";");
                else if(Current.Text!="")Need("\n");
            }
            if(depth>0)Need("}");
            else if(Current.Text!="")throw Current.Error("Unexpected closing brace.");
            return s=>{foreach(var step in code)step(s);};
        }
        private bool RequireLog(){Need(".");Need("log");return true;}
        private int terms;
        private Expr Expression(int min=1,int depth=0)
        {
            var t=Current;
            if(depth>24)throw t.Error("Expression nesting limit.");
            if(depth==0)terms=0;
            if(++terms>64)throw t.Error("Expression too long.");
            Expr left;
            if(Calls.TryGetValue(t.Text,out var fn) && fn.Result is {} kind)
            {
                pos++;left=new(kind,Call(t,fn.Parameters,depth));
            }
            else if(Take("-"))
            {
                var operand=Expression(5,depth+1);
                if(operand.Type!=Kind.Number)throw t.Error("Expected a number.");
                left=new(Kind.Number,s=>{s.Tick(t);return -(double)operand.Eval(s);});
            }
            else if(Take("(")){left=Expression(1,depth+1);Need(")");}
            else
            {
                if(t.Text=="")throw t.Error("Missing expression.");
                pos++;
                if(t.Text.StartsWith('"'))
                {
                    if(t.Text.Length<2 || t.Text.Any(c=>c<' '))throw t.Error("Invalid string literal.");
                    string str;
                    try {str=System.Text.Json.JsonSerializer.Deserialize<string>(t.Text)!;}
                    catch(System.Text.Json.JsonException){throw t.Error("Invalid string literal.");}
                    left=new(Kind.Text,s=>{s.Tick(t);return str;});
                }
                else if(t.Text==(lang==BlockLanguage.Python?"True":"true") || t.Text==(lang==BlockLanguage.Python?"False":"false"))
                    left=new(Kind.Bool,s=>{s.Tick(t);return t.Text is "true" or "True";});
                else if(char.IsAsciiDigit(t.Text[0]) && double.TryParse(t.Text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n) && double.IsFinite(n))
                    left=new(Kind.Number,s=>{s.Tick(t);return n;});
                else if(names.TryGetValue(t.Text,out var type))left=new(type,s=>{s.Tick(t);return s.Values[t.Text];});
                else throw t.Error("Unknown name or unsupported expression.");
            }
            while(true)
            {
                var op=Current;
                if(lang==BlockLanguage.FSharp && op.Text=="=")op=op with {Text="=="};
                int priority=op.Text switch {"==" or "!="=>1,">" or "<" or ">=" or "<="=>2,"+" or "-"=>3,"*" or "/"=>4,_=>0};
                if(priority<min)return left;
                pos++;
                var right=Expression(priority+1,depth+1);
                left=Binary(left,op,right,priority);
            }
        }
        private static Expr Binary(Expr a,Token op,Expr b,int priority)
        {
            bool join=op.Text=="+" && (a.Type==Kind.Text || b.Type==Kind.Text);
            if(!join && (a.Type!=b.Type || priority>1 && a.Type!=Kind.Number))throw op.Error("Incompatible operands.");
            return new(join?Kind.Text:priority<=2?Kind.Bool:Kind.Number,s=>{
                s.Tick(op);
                var x=a.Eval(s);var y=b.Eval(s);
                if(join)
                {
                    var text=Show(x)+Show(y);
                    return text.Length<=MaxText?text:throw op.Error("Text limit reached.");
                }
                if(priority==1)return Equals(x,y)==(op.Text=="==");
                double l=(double)x,r=(double)y;
                if(priority==2)return op.Text switch {">"=>l>r,"<"=>l<r,">="=>l>=r,_=>l<=r};
                double result=op.Text switch {"+"=>l+r,"-"=>l-r,"*"=>l*r,_=>l/r};
                return double.IsFinite(result)?result:throw op.Error("Non-finite arithmetic.");
            });
        }
    }
}
