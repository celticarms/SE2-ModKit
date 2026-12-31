using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SE2ML;

internal static partial class ModManager
{
    static string? debugId;
    static string? debugRoot;

    internal static void SelectDebugMod(DirectoryInfo folder,string? id)
    {
        if(string.IsNullOrEmpty(id) || !Regex.IsMatch(id,@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z") ||
            id.Equals("DevConsole",StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(folder.FullName,"sources.json")))return;
        debugId=id;
        debugRoot=Path.Combine(folder.FullName,".debug",id);
    }

    static Assembly LoadImage(ModSpace space,Slot slot,byte[] image)
    {
        if(!slot.Id.Equals(debugId,StringComparison.OrdinalIgnoreCase))
            return space.LoadFromStream(new MemoryStream(image,false));
        // A real path lets managed debuggers discover the PDB. The build output stays writable.
        var folder=Path.Combine(debugRoot!,Convert.ToHexString(SHA256.HashData(image)));
        Directory.CreateDirectory(folder);
        var dll=Path.Combine(folder,slot.Id+".mod.dll");
        if(!File.Exists(dll))File.WriteAllBytes(dll,image);
        if(!File.ReadAllBytes(dll).AsSpan().SequenceEqual(image))throw new IOException("Debug copy changed.");
        var pdb=Path.ChangeExtension(dll,".pdb");
        var original=Path.ChangeExtension(slot.Path,".pdb");
        if(!File.Exists(pdb) && File.Exists(original))File.Copy(original,pdb);
        return space.LoadFromAssemblyPath(dll);
    }

    // Keep symbols mapped during a managed debug session. The game may be paused
    // at a breakpoint, so observe attachment again after the runtime resumes.
    const string DebugHold = "Clear breakpoints, continue and detach the debugger before changing this mod.";
    static readonly DetachGuard guard = new();
    static bool DebugBusy(string id)
    {
        if (!id.Equals(debugId, StringComparison.OrdinalIgnoreCase)) return false;
        lock (guard) return guard.Hold(System.Diagnostics.Debugger.IsAttached, Environment.TickCount64);
    }

    // A breakpoint can suspend the watcher longer than the grace interval.
    // Start timing on the first detached observation, never the last attached one.
    internal sealed class DetachGuard
    {
        bool attached;
        long resumeAt;
        internal bool Hold(bool current, long now)
        {
            if (current) return attached = true;
            if (attached)
            {
                attached = false;
                resumeAt = now + 3000;
            }
            return now < resumeAt;
        }
    }

    // Coalesce successive edits. Old collectible contexts can shadow the current PDB
    // on reattach. Only retire them after an idle interval away from detach.
    static long retireAfter;
    static void CollectIfIdle(string id)
    {
        if (retireAfter == 0 || Environment.TickCount64 < retireAfter || DebugBusy(id)) return;
        GC.Collect();
        retireAfter = 0;
    }

    internal static void WatchBuilds(CancellationToken stop)
    {
        if(debugId is not {} id || !Slots.TryGetValue(id,out var slot) || slot.Running==null)return;
        string last=Convert.ToHexString(SHA256.HashData(slot.Running.Image));
        var marker=Path.Combine(directory,slot.Id+".ready");
        LoaderRuntime.Log($"Watching Debug builds of {slot.Id} in process {Environment.ProcessId}");
        _=Task.Run(async ()=>{
            bool pending = false;
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(450));
            try{
                while(await timer.WaitForNextTickAsync(stop).ConfigureAwait(false)){
                    var busy = DebugBusy(id);
                    if(!File.Exists(marker))continue;
                    try{
                        var hash=File.ReadAllText(marker).Trim().ToUpperInvariant();
                        if(hash.Length!=64)continue;
                        if(hash==last){
                            if(!busy) CollectIfIdle(id);
                            continue;
                        }
                        lock(Operations){
                            if(closing || Slots.GetValueOrDefault(id)!=slot)return;
                            if(slot.Running==null)continue;
                            if(!File.Exists(Path.ChangeExtension(slot.Path,".pdb")))continue;
                            var image=File.ReadAllBytes(slot.Path);
                            if(Convert.ToHexString(SHA256.HashData(image))!=hash)continue;
                            if(busy || DebugBusy(id)){
                                if(!pending)LoaderRuntime.Log($"Holding {id} build until debugger detach and resume.");
                                pending=true;
                                continue;
                            }
                            pending=false;
                            last=hash;
                            if(slot.Running.Image.AsSpan().SequenceEqual(image))continue;
                            var result=Manage(["reload",slot.Id],stop,image);
                            if(result==DebugHold){last=Convert.ToHexString(SHA256.HashData(slot.Running.Image));continue;}
                            if(result.EndsWith(" reloaded.",StringComparison.Ordinal))
                                retireAfter=Environment.TickCount64+8000;
                            LoaderRuntime.Log($"Hot reload {hash[..12]}: {result}");
                        }
                    }catch(IOException){ /* An in-progress copy will be checked again. */ }
                    catch(Exception e) when(e is not OperationCanceledException){LoaderRuntime.Log($"Debug watcher: {e.Message}");}
                }
            }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        });
    }
}
