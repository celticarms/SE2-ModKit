using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SE2ML;

internal sealed record ModBundle(string Id,Manifest Metadata,byte[] Image,byte[] Json,string Hash)
{
    const int Limit=32*1024*1024;
    internal static void ValidateId(string id)
    {
        if(!Regex.IsMatch(id,@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z") ||
            Regex.IsMatch(id,@"^(DevConsole|CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$",RegexOptions.IgnoreCase))
            throw new InvalidDataException($"Invalid or reserved mod ID: {id}");
    }

    internal static ModBundle Read(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>Limit)throw new InvalidDataException("Package exceeds 32 MiB.");
        string hash=Convert.ToHexString(SHA256.HashData(stream));
        stream.Position=0;
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        if(zip.Entries.Count!=2)throw new InvalidDataException("Expected a DLL and manifest at the package root.");
        var dll=zip.Entries.Single(x=>x.FullName.EndsWith(".mod.dll",StringComparison.Ordinal));
        string id=dll.FullName[..^8];
        ValidateId(id);
        static byte[] Bytes(ZipArchiveEntry entry,int max){
            if(entry.Length<=0 || entry.Length>max)throw new InvalidDataException("Invalid entry size.");
            var data=new byte[(int)entry.Length];
            using var input=entry.Open();
            input.ReadExactly(data);
            if(input.ReadByte()!=-1)throw new InvalidDataException("Entry size mismatch.");
            return data;
        }
        byte[] json=Bytes(zip.GetEntry(id+".mod.json")??throw new InvalidDataException("Missing matching manifest."),65536);
        var meta=Manifest.ParsePackage(json,id);
        foreach(var name in meta.Requires.Keys)ValidateId(name);
        var image=Bytes(dll,Limit);
        using var pe=new PEReader(new MemoryStream(image));
        if(!pe.HasMetadata)throw new InvalidDataException("Expected a managed DLL.");
        return new(id,meta,image,json,hash);
    }
}

internal sealed record ModRow(string Id,Version Version,string State,string Requires);

internal static partial class ModManager
{
    private static string directory="";
    private static bool catalogOnly;
    private static string DisabledFile(Slot slot)=>Path.Combine(directory,slot.Id+".disabled");
    private static void Persist(Slot slot,bool enabled)
    {
        if(enabled)File.Delete(DisabledFile(slot));
        else File.WriteAllText(DisabledFile(slot),"Disabled by SE2 ModKit");
    }
    internal static ModRow[] Rows()
    {
        lock(Operations)return Slots.Values.OrderBy(x=>x.Id).Select(s=>new ModRow(s.Id,s.Metadata.Version,s.Status,
            string.Join(", ",s.Metadata.Requires.Select(d=>$"{d.Key} >= {d.Value}")))).ToArray();
    }

    static bool Enabled(Slot s)=>catalogOnly?s.Status=="enabled on launch":s.Running!=null;
    static void CheckEditable(Slot s)
    {
        if(DebugBusy(s.Id))throw new InvalidOperationException(DebugHold);
        if(s.Pinned || !Path.GetFullPath(s.Path).Equals(Path.Combine(directory,s.Id+".mod.dll"),StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.Combine(directory,"sources.json")))
            throw new InvalidOperationException("Console and development source overrides cannot be managed as packages.");
    }
    static void CheckDependents(string id)
    {
        var dependent=Slots.Values.FirstOrDefault(x=>Enabled(x) && x.Metadata.Requires.ContainsKey(id));
        if(dependent!=null)throw new InvalidOperationException($"Disable {dependent.Id} first. It depends on {id}.");
    }

    internal static string Change(string action,string id)
    {
        lock(Operations){
            if(closing)throw new InvalidOperationException("Host closing.");
            if(!Slots.TryGetValue(id,out var slot))throw new InvalidOperationException("Select an installed mod.");
            CheckEditable(slot);
            if(action=="remove"){
                CheckDependents(id);
                var json=Path.ChangeExtension(slot.Path,".json");
                var backup=Directory.CreateDirectory(Path.Combine(directory,"Removed",Guid.NewGuid().ToString("N"))).FullName;
                Persist(slot,false);
                Stop(slot);
                slot.Status="disabled";
                File.Move(slot.Path,Path.Combine(backup,Path.GetFileName(slot.Path)));
                Slots.Remove(id);
                if(File.Exists(json))File.Move(json,Path.Combine(backup,Path.GetFileName(json)));
                File.Delete(DisabledFile(slot));
                return $"{id} removed. Backup in {backup}";
            }
            if(!catalogOnly){
                if(action=="disable" && slot.Running==null){Persist(slot,false);if(!slot.Status.StartsWith("incompatible"))slot.Status="disabled";return $"{id} disabled.";}
                return Manage([action,id],CancellationToken.None);
            }
            if(action=="enable"){
                if(slot.Status.StartsWith("incompatible"))return slot.Status;
                foreach(var (dep,min) in slot.Metadata.Requires)
                    if(!Slots.TryGetValue(dep,out var other)||!Enabled(other)||other.Metadata.Version<min)
                        throw new InvalidOperationException($"Enable {dep} >= {min} first.");
            }else if(action=="disable")CheckDependents(id);
            else throw new InvalidOperationException("Reload inside SE2.");
            Persist(slot,action=="enable");
            slot.Status=action=="enable"?"enabled on launch":"disabled by user";
            return $"{id} {slot.Status}";
        }
    }

    internal static string Install(IReadOnlyList<ModBundle> selected)
    {
        lock(Operations){
            if(closing || string.IsNullOrEmpty(directory))throw new InvalidOperationException("Manager unavailable.");
            if(selected.Count is <1 or >16)throw new InvalidDataException("Select 1–16 packages.");
            var input=selected.ToDictionary(p=>p.Id,StringComparer.OrdinalIgnoreCase);
            var order=new List<ModBundle>();
            var visiting=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Visit(ModBundle p){
                if(order.Contains(p))return;
                if(!visiting.Add(p.Id))throw new InvalidDataException("Dependency cycle through "+p.Id);
                var current=Slots.GetValueOrDefault(p.Id);
                CheckEditable(current??new Slot(p.Id,Path.Combine(directory,p.Id+".mod.dll")));
                if(current!=null){
                    if(current.Metadata.Version>=p.Metadata.Version)throw new InvalidOperationException($"{p.Id} needs a newer version.");
                    CheckDependents(p.Id);
                }
                foreach(var (dep,min) in p.Metadata.Requires){
                    var installed=Slots.GetValueOrDefault(dep);
                    if(input.TryGetValue(dep,out var update) && update.Metadata.Version>=min){
                        if(installed!=null && !Enabled(installed))throw new InvalidOperationException("Enable "+dep+" first.");
                        Visit(update);
                    }else if(installed==null || !Enabled(installed) || installed.Metadata.Version<min)
                        throw new InvalidOperationException($"Include or enable {dep} >= {min}.");
                }
                visiting.Remove(p.Id);
                order.Add(p);
            }
            foreach(var p in selected)Visit(p);
            var done=new List<string>();
            foreach(var p in order){
                try{Apply(p);done.Add(p.Id+" v"+p.Metadata.Version);}
                catch(Exception e){throw new InvalidOperationException($"Applied [{string.Join(", ",done)}]. {p.Id} failed: {e.Message}",e);}
            }
            return "Installed "+string.Join(", ",done);
        }
    }

    private static void Apply(ModBundle p)
    {
        var old=Slots.GetValueOrDefault(p.Id);
        var slot=new Slot(old?.Id??p.Id,old?.Path??Path.Combine(directory,p.Id+".mod.dll")){Metadata=p.Metadata};
        string json=Path.ChangeExtension(slot.Path,".json");
        byte[]? Save(string file)=>File.Exists(file)?File.ReadAllBytes(file):null;
        var oldJson=Save(json);
        var oldImage=Save(slot.Path);
        if(old==null && (oldImage!=null || oldJson!=null))throw new IOException("Files already exist. Reopen the manager.");
        var previous=old?.Running;
        bool disabled=File.Exists(DisabledFile(slot));
        bool start=!disabled && (old==null || Enabled(old));
        var next=start && !catalogOnly?Prepare(slot,p.Image):null;
        static void Write(string path,byte[]? bytes){
            if(bytes==null){File.Delete(path);return;}
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllBytes(temp,bytes);File.Move(temp,path,true);}
            finally{File.Delete(temp);}
        }
        // The disabled marker keeps an interrupted two-file update from starting automatically.
        Persist(slot,false);
        if(old!=null)Stop(old);
        try{
            Write(json,p.Json);
            Write(slot.Path,p.Image);
            Slots[slot.Id]=slot;
            if(next!=null)Activate(slot,next);
            else if(start)slot.Status="enabled on launch";
            if(start)Persist(slot,true);
        }catch{
            if(slot.Running!=null)Stop(slot);
            Slots.Remove(slot.Id);
            Write(json,oldJson);
            Write(slot.Path,oldImage);
            if(old!=null){
                Slots[old.Id]=old;
                if(previous!=null)Activate(old,Prepare(old,previous.Image));
            }
            if(!disabled)Persist(slot,true);
            throw;
        }
        LoaderRuntime.Log($"Installed {slot.Id} {slot.Metadata.Version} SHA256 {p.Hash}");
    }
}
