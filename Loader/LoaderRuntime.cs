using System.Reflection;

namespace SE2ML;

internal static class LoaderRuntime
{
    private static readonly object Gate = new();
    private static readonly string Root = Path.GetDirectoryName(typeof(LoaderRuntime).Assembly.Location)!;
    internal static void Log(string message)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Path.Combine(Root, "SE2ML.log"),
                    $"{DateTime.UtcNow:O} pid={Environment.ProcessId} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static int started;
    private static FileStream? managerLock;
    private static readonly CancellationTokenSource managerStop=new();
    internal static void StopManager()
    {
        managerStop.Cancel();
        if(managerLock==null)return;
        try{File.Delete(Path.Combine(Root,"Session.active"));}
        catch(IOException ex){Log(ex.Message);}
        finally{managerLock.Dispose();managerLock=null;}
    }

    internal static void Start(bool native = false)
    {
        var host = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        try
        {
            Log($"Starting {host} on {Environment.Version}");
            var folder = Directory.CreateDirectory(Path.Combine(Root, "Mods"));
            var ui=Path.Combine(Root,"ModManager.dll");
            bool managed=native && File.Exists(ui);
            bool safe=Environment.GetEnvironmentVariable("SE2ML_SAFE_MODE")=="1";
            if(managed){
                managerLock=new FileStream(Path.Combine(Root,"Manager.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                var marker=Path.Combine(Root,"Session.active");
                safe|=File.Exists(marker);
                File.WriteAllText(marker,Environment.ProcessId.ToString());
            }
            if(safe)Log("Safe mode: skipped startup mods.");
            if(native && !safe && File.Exists(Path.Combine(Root,"Start-SE2.ps1")))
                ModManager.SelectDebugMod(folder,Environment.GetEnvironmentVariable("SE2ML_WATCH_MOD"));
            ModManager.Start(folder,safe:safe);
            ModManager.WatchBuilds(managerStop.Token);
            if(managed){
                try{
                    var assembly=System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(LoaderRuntime).Assembly)!.LoadFromAssemblyPath(ui);
                    assembly.GetType("StudioManager.Entry",true)!.GetMethod("Open")!.Invoke(null,[Root,managerStop.Token,safe]);
                }catch(Exception error){Log("Manager UI unavailable: "+error);}
            }
            Log($"Loaded {ModManager.Names().Length} mod(s)");
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => Observe(e.LoadedAssembly);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) Observe(assembly);
            if (!native && host == "SpaceEngineers2")
                Bridge.Install(Log, ModManager.Transition);
        }
        catch (Exception ex) { Log($"Loader failed: {ex}"); }
    }

    internal static void PublishSession(BlockInfo[]? snapshot, Action<int,long>? bind = null, string? storageId = null,
        Action? beforeLoaded = null)
    {
        var world = Bridge.SetSession(snapshot,bind);
        if (world == null) return;
        // The whole index must be bound before a mod can inspect other endpoints on first load.
        if (snapshot != null) beforeLoaded?.Invoke();
        ModManager.Transition(world with { StorageId = storageId }, snapshot != null);
    }

    internal static void PublishBlock(BlockInfo block, bool added)
    {
        ModManager.Publish(block,added);
    }

    private static void Observe(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        if (name is not ("Game2.Game" or "Game2.Simulation" or "Game2.Client" or "SmokeHost")) return;
        ModManager.Observe(name);
    }
}
