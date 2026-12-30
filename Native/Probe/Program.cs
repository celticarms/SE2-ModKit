using System.Reflection;
using System.Runtime.Loader;

if (args.Length is not (3 or 4) || args[2] is not ("dev" or "argument"))
    throw new ArgumentException("Expected Game2 directory, plugin DLL, dev or argument, and optional runtime version");
Console.WriteLine($"Plugin probe runtime: .NET {Environment.Version}");
if (args.Length == 4 && Environment.Version != Version.Parse(args[3]))
    throw new InvalidOperationException($"Expected .NET {args[3]}, running {Environment.Version}");
var dir = Path.GetFullPath(args[0]);
var plugin = Path.GetFullPath(args[1]);
AssemblyLoadContext.Default.Resolving += (_,name) =>
{
    var path = Path.Combine(dir,name.Name+".dll");
    return File.Exists(path) ? Assembly.LoadFrom(path) : null;
};
var core = Assembly.LoadFrom(Path.Combine(dir,"VRage.Core.dll"));
var host = core.GetType("Keen.VRage.Core.Plugins.PluginHost",true)!;
using var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"SpaceEngineers2.runtimeconfig.json")));
var properties = config.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");
if (properties.TryGetProperty("DEV_PLUGINS",out var defaults))
{
    var setting = defaults.GetString();
    if (setting != @"..\Game2.ContentBuilder\Game2.ContentBuilder.csproj")
        throw new InvalidOperationException("Review the changed DEV_PLUGINS value before testing");
    AppContext.SetData("DEV_PLUGINS",args[2] == "dev" ? setting + ";" + plugin : setting);
}
string[] options = args[2] == "dev" ? [] : ["-plugins:" + plugin];
using var instance = (IDisposable)Activator.CreateInstance(host, new object[] { options })!;
var plugins = (System.Collections.IList)host.GetField("Plugins")!.GetValue(instance)!;
Console.WriteLine($"ContentBuilder assembly present: {AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Game2.ContentBuilder")}");
foreach (var item in plugins) Console.WriteLine($"Host plugin: {item.GetType().FullName}");
if (plugins.Cast<object>().Count(p => p.GetType().FullName == "SE2ML.Native.NativePlugin") != 1)
    throw new InvalidOperationException("Expected one SE2ML native plugin");
Console.WriteLine("Retail PluginHost accepted SE2ML");
// Exercise dispatch only. The adapter does not use an initialized engine in this test.
var projects = host.GetMethod("InvokeOnBeforeProjectsLoaded")!;
projects.Invoke(instance,[Activator.CreateInstance(projects.GetParameters()[0].ParameterType)]);
host.GetMethod("InvokeOnBeforeEngineInstantiated")!.Invoke(instance,[null]);

// A valid player identity can precede replication. Exercise the real game component before scene attachment.
var adapter = plugins.Cast<object>().Single(p => p.GetType().FullName == "SE2ML.Native.NativePlugin");
var observer = adapter.GetType().Assembly.GetType("SE2ML.Native.ClientObserver",true)!;
var read = observer.GetMethod("ReadBuilderSettings",BindingFlags.Static|BindingFlags.NonPublic)!;
var parameters = read.GetParameters();
var store = Activator.CreateInstance(parameters[0].ParameterType)!;
var identity = Activator.CreateInstance(parameters[1].ParameterType,
    BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,[1L],null)!;
if (store.GetType().GetProperty("IsReplicated")!.GetValue(store) is not false ||
    identity.GetType().GetMethod("IsValid")!.Invoke(identity,null) is not true)
    throw new InvalidOperationException("Expected a valid player before replication.");
object?[] sample = [store,identity,false];
if (read.Invoke(null,sample)!=null || sample[2] is not true)
    throw new InvalidOperationException("Builder read must wait for player data.");
sample[0]=null;
if (read.Invoke(null,sample)!=null || sample[2] is not false)
    throw new InvalidOperationException("Missing store should report unavailable.");
Console.WriteLine("Builder skipped missing and unreplicated player settings.");
