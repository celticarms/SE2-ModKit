using SE2ML;
using SE2ML.Tools;

static IEnumerable<string> ReadSharedLog(string path)
{
    // The loader can append lifecycle messages while a test checks earlier entries.
    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    using var input = new StreamReader(file);
    while(input.ReadLine() is { } line) yield return line;
}

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

ChannelTests.Run();
if(args is ["--sdk-probe",var sdkOutput])
{
    await SdkProbe.Run(sdkOutput);
    return;
}

var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Mods")).FullName;
foreach (var name in new[] { "DevConsole", "HelloWorld", "ConsoleTests" })
    File.Copy(Path.Combine(AppContext.BaseDirectory, name + ".dll"), Path.Combine(folder, name + ".mod.dll"), true);
var sample = Path.Combine(AppContext.BaseDirectory, "rebuild", "HelloWorld.mod.dll");
Directory.CreateDirectory(Path.GetDirectoryName(sample)!);
File.Copy(Path.Combine(folder, "HelloWorld.mod.dll"), sample, true);
File.WriteAllText(Path.Combine(folder, "sources.json"), System.Text.Json.JsonSerializer.Serialize(
    new Dictionary<string, string> { ["HelloWorld.mod.dll"] = sample }));
LoaderRuntime.Start();
var logs = new List<string>();
var owner = ModHost.Create("SampleManager", logs.Add);
var other = ModHost.Create("Other", logs.Add);
var console = new Commands(other);
Check((await console.Execute("chat test")).Contains("loaded client world"),"Chat accepted outside a world");
var chatWorld=new WorldInfo(117);
ClientAccess.Open(new SessionInfo("Console",true,false,true,null,null,null,null),[]);
try
{
    other.Transition(chatWorld,true);
    string? input=null;
    other.ChatEntered+=message=>{ input=message.Text; message.Suppress(); };
    Check((await console.Execute(" /se2ml CHAT /locate Main  Door ")).Contains("Queued"),"Chat routing");
    ChatAccess.Drain([other],0);
    Check(input=="/locate Main  Door","Chat command changed");
}
finally
{
    other.Transition(chatWorld,false);
    ClientAccess.Close();
    ChatAccess.Clear();
}
Check(owner.LoadedMods().SequenceEqual(["DevConsole", "HelloWorld"]), "Unexpected mod list");
Check((await console.Execute("hello")).Contains("Hello from HelloWorld!"), "External mod command failed");
Check((await console.Execute("help")).Contains("[HelloWorld]"), "Missing help");
Check(!Commands.Help.Contains("abandoned"), "Failed mod leaked a command");
Check(ReadSharedLog(Path.Combine(AppContext.BaseDirectory, "SE2ML.log")).Any(line =>
    line.Contains($"pid={Environment.ProcessId} Skipped ConsoleTests.mod.dll: System.Exception: fixture load failure")), "Failed mod fixture did not run");

var registration = owner.RegisterCommand("im", "status or scan", async (args, token) =>
{
    await Task.Yield();
    token.ThrowIfCancellationRequested();
    return string.Join("|", args);
}) ?? throw new Exception("Registration failed");
Check(await console.Execute(" /se2ml IM  scan Green Station ") == "scan|Green|Station", "Argument forwarding");
Check((await console.Execute("help IM")).Contains("status or scan  [SampleManager]"), "Missing custom help");
Check(other.RegisterCommand("Im", "collision", (_, _) => Task.FromResult("bad")) == null, "Duplicate");
foreach (var name in new[] { "chat", "help", "clear", "GRIDS", "inventory", "mods", "inspect", "blocks" })
    Check(owner.RegisterCommand(name, "collision", (_, _) => Task.FromResult("bad")) == null, name);
Check(await console.Execute("im status") == "status", "Original handler lost");
registration.Dispose();
Check((await console.Execute("im")).StartsWith("Unknown"), "Unregister failed");
using var replacement = other.RegisterCommand("im", "new owner", (_, _) => Task.FromResult("new"));
registration.Dispose();
Check(await console.Execute("IM") == "new", "Old registration removed new owner");

using var broken = owner.RegisterCommand("fail", "throws", (_, _) => throw new Exception("fixture"));
Check((await console.Execute("fail")).Contains("[SampleManager] fail failed"), "Exception containment");
Check(logs.Any(s => s.Contains("Command fail failed")), "Missing failure log");
var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using var slow = owner.RegisterCommand("slow", "cancel", async (_, token) =>
{
    started.SetResult();
    try { await Task.Delay(Timeout.Infinite, token); }
    finally { stopped.SetResult(); }
    return "unexpected";
});
using var source = new CancellationTokenSource();
var pending = console.Execute("slow", source.Token);
await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
source.Cancel();
try { await pending; throw new Exception("Cancellation ignored"); }
catch (OperationCanceledException) { }
await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
using var stalled = owner.RegisterCommand("stalled", "ignores cancellation", (_, _) => release.Task);
using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
try
{
    await console.Execute("stalled", timeout.Token).WaitAsync(TimeSpan.FromSeconds(2));
    throw new Exception("Handler exceeded timeout");
}
catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
finally { release.SetResult("done"); }
Check(await console.Execute("im") == "new", "Console did not recover");
Console.WriteLine("Passed loader integration, help, arguments, collisions, disposal, failed load, errors and cancellation.");

var original = File.ReadAllBytes(sample);
var replacementImage = File.ReadAllBytes(Path.Combine(folder, "ConsoleTests.mod.dll"));
var block = new BlockInfo(1, 1, Guid.NewGuid(), "Example");
LoaderRuntime.PublishSession([block]);
Check((await console.Execute("mods list")).Contains("failed"), "Failed status missing");
Check((await console.Execute("mods disable DevConsole")).Contains("stays enabled"), "Console disabled");
Check((await console.Execute("mods reload missing")).Contains("Unknown mod"), "Unknown ID");
Check((await console.Execute("hello")).EndsWith("blocks: 1"), "Initial world missing");
var oldSpace = FindSpace();
File.WriteAllBytes(Path.Combine(folder, "HelloWorld.mod.dll"), [0]);
File.WriteAllBytes(sample, [1, 2, 3]);
Check((await console.Execute("mods reload HelloWorld")).Contains("Original still running"), "Bad DLL replaced mod");
Check((await console.Execute("hello")).EndsWith("blocks: 1"), "Bad DLL broke original");
File.WriteAllBytes(sample, replacementImage);
Check((await console.Execute("mods reload HelloWorld")).Contains("Previous DLL restarted"), "Rollback failed");
Check((await console.Execute("hello")).EndsWith("blocks: 1"), "Rollback lost world");
Check(!Commands.Help.Contains("abandoned"), "Rollback leaked command");
Environment.SetEnvironmentVariable("CONSOLE_TEST_REPLACEMENT", "1");
Check(await console.Execute("/se2ml MODS Reload helloworld") == "HelloWorld reloaded.", "Hot reload failed");
Check(await console.Execute("hello") == "replacement worlds=1 blocks=0", "Replacement did not receive world");
LoaderRuntime.PublishBlock(block, true);
Check(await console.Execute("hello") == "replacement worlds=1 blocks=1", "Block event routing");
var holdReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
AppContext.SetData("holdReady", holdReady);
var target = owner.GetBlocks().Single().Id;
var rows = TerminalService.Describe(target);
Check(rows.Length == 3 && rows[1].Value == 4, "Missing terminal controls");
await TerminalService.Apply(target, rows[0].Id, 0, default);
await TerminalService.Apply(target, rows[1].Id, 6, default);
await TerminalService.Apply(target, rows[2].Id, 1, default);
try { await TerminalService.Apply(target, rows[1].Id, 11, default); throw new Exception("Slider overflow"); }
catch (ArgumentOutOfRangeException) { }
var active=ModManager.Contexts().Single(m=>m.Id=="HelloWorld");
var packages=active.GetSessionMods();
Check(packages.Select(m=>m.Id).SequenceEqual(["DevConsole","HelloWorld"]) &&
    ReferenceEquals(packages[1],active.ThisMod) && active.ThisMod.DirectoryPath is { } modRoot &&
    Path.GetFileName(modRoot)=="HelloWorld","Missing active mod metadata");
string choiceKey="A";
int[]? chosen=null;
using(var panel=active.Terminal.RegisterPanel(b=>[
    new(new TerminalField("list","Items",TerminalKind.List)
        { Choices=[new(choiceKey,"First"),new("B","Second")], Multiple=true },edit=>chosen=edit.Selected.ToArray())
]))
{
    var entry=TerminalService.Describe(target).Single(r=>r.Field?.Id=="list");
    await TerminalService.Apply(target,entry,new(Selected:[1,0]),default);
    Check(chosen!=null && chosen.SequenceEqual([1,0]),"List values");
    try { await TerminalService.Apply(target,entry,new(Selected:[2]),default); throw new Exception("Bad selection"); }
    catch(ArgumentException) { }
    choiceKey="replacement";
    try { await TerminalService.Apply(target,entry,new(Selected:[0]),default); throw new Exception("Stale selection"); }
    catch(InvalidOperationException) { }
    panel.Dispose();
    try { await TerminalService.Apply(target,entry,new(Selected:[1]),default); throw new Exception("Stale panel"); }
    catch(InvalidOperationException) { }
}
var waiting = console.Execute("hold");
var logPath = Path.Combine(AppContext.BaseDirectory, "SE2ML.log");
int Count(string message) => ReadSharedLog(logPath).Count(line =>
    line.Contains($"pid={Environment.ProcessId} [HelloWorld] {message}"));
await holdReady.Task.WaitAsync(TimeSpan.FromSeconds(2));
Check(await console.Execute("mods disable HelloWorld") == "HelloWorld disabled.", "Disable failed");
Check(await waiting.WaitAsync(TimeSpan.FromSeconds(2)) == "HelloWorld stopped.", "Command not cancelled");
Check(Count("clicked") == 1 && Count("limit 6") == 1 && Count("active True") == 1, "Control execution");
Check(TerminalService.Describe(target).Length == 0, "Stale controls");
try { await TerminalService.Apply(target, rows[0].Id, 0, default); throw new Exception("Stale control invoked"); }
catch (InvalidOperationException) { }
Check(Count("world detached") == 1 && Count("unloaded") == 1 && Count("disposed") == 1, "Cleanup callbacks");
LoaderRuntime.PublishBlock(block, true);
Check(Count("received block") == 1, "Disabled mod got callback");
Check((await console.Execute("hello")).StartsWith("Unknown") && !owner.LoadedMods().Contains("HelloWorld"), "Disabled mod visible");
File.WriteAllBytes(sample, original);
Check(await console.Execute("mods enable HelloWorld") == "HelloWorld enabled.", "Enable failed");
Check((await console.Execute("mods enable HelloWorld")).Contains("already enabled"), "Double enable");
Check((await console.Execute("hello")).EndsWith("blocks: 1"), "World not replayed");
LoaderRuntime.PublishSession(null);
owner.Stop();
Check(owner.RegisterCommand("late", "stale", (_, _) => Task.FromResult("bad")) == null, "Stopped owner registered");
try { await owner.SetEnabledAsync(1, false); throw new Exception("Stopped owner wrote"); }
catch (OperationCanceledException) { }
ModManager.Shutdown();
Check(ModManager.Packages().Length==0 && active.GetSessionMods().IsEmpty,"Stale session catalog");
Check(!owner.LoadedMods().Any() && (await console.Execute("hello")).StartsWith("Unknown"), "Shutdown failed");
for (int i = 0; i < 10 && oldSpace.IsAlive; i++)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    await Task.Delay(10);
}
Check(!oldSpace.IsAlive, "Old load context still rooted");
Console.WriteLine("Passed DLL replacement, rollback, world replay, callbacks, shutdown and collectible unload.");

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static WeakReference FindSpace() => new(System.Runtime.Loader.AssemblyLoadContext.All.Single(s => s.Name == "HelloWorld"));

public sealed class BrokenMod : IMod, IDisposable
{
    private ModContext? api;
    public void OnLoad(ModContext context)
    {
        if (context.Id == "HelloWorld" && Environment.GetEnvironmentVariable("CONSOLE_TEST_REPLACEMENT") == "1")
        {
            api = context;
            context.Terminal.Button("Log", (b, _) => { context.Log("clicked"); return Task.CompletedTask; });
            context.Terminal.Slider("Limit", 0, 10, _ => 4, (b, v, _) => { context.Log($"limit {v}"); return Task.CompletedTask; });
            context.Terminal.Toggle("Active", _ => false, (b, v, _) => { context.Log($"active {v}"); return Task.CompletedTask; });
            int worlds = 0, blocks = 0;
            context.WorldLoaded += _ => worlds++;
            context.WorldUnloaded += _ => context.Log("world detached");
            context.BlockAdded += _ => { blocks++; context.Log("received block"); };
            context.RegisterCommand("hello", "replacement", (_, _) =>
                Task.FromResult($"replacement worlds={worlds} blocks={blocks}"));
            context.RegisterCommand("hold", "pending", async (_, token) =>
            {
                ((TaskCompletionSource)AppContext.GetData("holdReady")!).SetResult();
                await Task.Delay(Timeout.Infinite, token);
                return "unexpected";
            });
            return;
        }
        context.RegisterCommand("abandoned", "fixture", (_, _) => Task.FromResult("bad"));
        throw new Exception("fixture load failure");
    }
    public void OnUnload()
    {
        if (api?.Stopping.IsCancellationRequested == true) api.Log("unloaded");
    }
    public void Dispose() => api?.Log("disposed");
}
