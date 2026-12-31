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

    static async Task RetireSymbols(CancellationToken stop)
    {
        try{
            await Task.Delay(1000,stop).ConfigureAwait(false);
            GC.Collect();
            await Task.Delay(1200,stop).ConfigureAwait(false);
            GC.Collect();
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
    }

    internal static void WatchBuilds(CancellationToken stop)
    {
        if(debugId is not {} id || !Slots.TryGetValue(id,out var slot) || slot.Running==null)return;
        string last=Convert.ToHexString(SHA256.HashData(slot.Running.Image));
        var marker=Path.Combine(directory,slot.Id+".ready");
        LoaderRuntime.Log($"Watching Debug builds of {slot.Id} in process {Environment.ProcessId}");
        _=Task.Run(async ()=>{
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(450));
            try{
                while(await timer.WaitForNextTickAsync(stop).ConfigureAwait(false)){
                    if(!File.Exists(marker))continue;
                    try{
                        var hash=File.ReadAllText(marker).Trim().ToUpperInvariant();
                        if(hash.Length!=64 || hash==last)continue;
                        lock(Operations){
                            if(closing || Slots.GetValueOrDefault(id)!=slot)return;
                            if(slot.Running==null)continue;
                            if(!File.Exists(Path.ChangeExtension(slot.Path,".pdb")))continue;
                            var image=File.ReadAllBytes(slot.Path);
                            if(Convert.ToHexString(SHA256.HashData(image))!=hash)continue;
                            last=hash;
                            if(slot.Running.Image.AsSpan().SequenceEqual(image))continue;
                            var result=Manage(["reload",slot.Id],stop,image);
                            LoaderRuntime.Log($"Hot reload {hash[..12]}: {result}");
                            // Collect retired debug contexts so a later debugger attach can bind to the new file.
                            // Keep this off the simulation thread and outside the management lock.
                            if(result.EndsWith(" reloaded.",StringComparison.Ordinal))_=RetireSymbols(stop);
                        }
                    }catch(IOException){ /* An in-progress copy will be checked again. */ }
                    catch(Exception e) when(e is not OperationCanceledException){LoaderRuntime.Log($"Debug watcher: {e.Message}");}
                }
            }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        });
    }
}
