using System.IO.Compression;
using SE2ML;

public sealed class RejectStartup:IMod
{
    public void OnLoad(ModContext context)=>throw new InvalidOperationException("Intentional startup failure");
}

internal static class DistributionTests
{
    internal static void Run(DirectoryInfo root)
    {
        ModBundle Make(string id,string version="1.0.0",string deps="{}",bool broken=false){
            var file=Path.Combine(root.FullName,Guid.NewGuid()+".se2mod");
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Create)){
                zip.CreateEntryFromFile((broken?typeof(RejectStartup):typeof(HelloWorld)).Assembly.Location,id+".mod.dll");
                using var stream=zip.CreateEntry(id+".mod.json").Open();
                using var text=new StreamWriter(stream);
                text.Write($$"""{"id":"{{id}}","version":"{{version}}","minApi":"0.30.0","requires":{{deps}}}""");
            }
            return ModBundle.Read(file);
        }
        void Assert(bool ok){if(!ok)throw new Exception("Distribution invariant failed");}
        void Reject(Action action){
            try{action();}
            catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException){return;}
            throw new Exception("Accepted invalid distribution operation");
        }
        Reject(()=>Make("../Escape"));
        Reject(()=>Make("DevConsole"));
        var consumer=Make("Shop",deps:"""{"Tools":"1.0.0"}""");
        Reject(()=>ModManager.Install([consumer]));
        Reject(()=>ModManager.Install([consumer,Make("Tools",deps:"""{"Shop":"1.0.0"}""")]));
        ModManager.Install([consumer,Make("Tools")]);
        Assert(ModManager.Names().TakeLast(2).SequenceEqual(["Tools","Shop"]));
        Reject(()=>ModManager.Change("remove","Tools"));
        Reject(()=>ModManager.Install([consumer]));
        Reject(()=>ModManager.Install([Make("Shop","1.1.0",broken:true)]));
        Assert(File.ReadAllBytes(Path.Combine(root.FullName,"Shop.mod.dll")).SequenceEqual(consumer.Image));
        Assert(ModManager.Packages().Single(m=>m.Id=="Shop").Requirements.ContainsKey("Tools"));
        ModManager.Change("disable","Shop");
        ModManager.Install([Make("Shop","1.2.0")]);
        Assert(File.Exists(Path.Combine(root.FullName,"Shop.disabled")) && !ModManager.Names().Contains("Shop"));
        ModManager.Change("enable","Shop");
        Assert(ModManager.Packages().Single(m=>m.Id=="Shop").Version==new Version(1,2,0));
        ModManager.Change("remove","Shop");
        ModManager.Change("remove","Tools");
        Assert(!File.Exists(Path.Combine(root.FullName,"Shop.mod.dll")));
        Console.WriteLine("Distribution checks passed for IDs, dependencies, cycles, rollback, disabled update and removal");
    }
}
