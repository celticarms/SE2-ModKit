using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace SE2ML;

internal static partial class ModManager
{
    // Serialize management separately from game callbacks. Never hold Events for disk I/O or OnLoad.
    private static readonly object Operations = new();
    private static readonly object Events = new();
    private static readonly Dictionary<string, Slot> Slots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<ModContext> Active = [];
    // Client callbacks can read metadata while the server is dispatching a block event.
    // Avoid acquiring Events from inside a script's callback lock.
    private static volatile SessionMod[] packages=[];
    internal static SessionMod[] Packages() => packages;
    private static void RefreshPackages() => packages=Active.Select(m=>m.ThisMod).ToArray();
    private static readonly HashSet<string> Assemblies = new(StringComparer.Ordinal);
    private static WorldInfo? world;
    private static bool closing;

    private sealed class ModSpace(string id) : AssemblyLoadContext(id, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name) =>
            name.Name == typeof(IMod).Assembly.GetName().Name ? typeof(IMod).Assembly : null;
    }

    private sealed class Slot(string id, string path)
    {
        internal readonly string Id = id;
        internal readonly string Path = path;
        internal bool Pinned => Id.Equals("DevConsole", StringComparison.OrdinalIgnoreCase);
        internal Manifest Metadata = Manifest.Legacy;
        internal Instance? Running;
        internal string Status = "disabled";
    }

    private sealed record Instance(ModContext Context, IMod Mod, ModSpace? Space, byte[] Image);

    internal static void Start(DirectoryInfo folder,bool offline=false,bool safe=false)
    {
        lock (Operations)
        {
            directory=folder.FullName;
            catalogOnly=offline;
            var map = Path.Combine(folder.FullName, "sources.json");
            var sources = File.Exists(map)
                ? JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(map)) : null;
            foreach (var file in folder.GetFiles("*.mod.dll").OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                var id = file.Name[..^8];
                var slot = new Slot(id, sources?.GetValueOrDefault(file.Name) ?? file.FullName);
                Slots.Add(id, slot);
                try { slot.Metadata = Manifest.Read(Path.ChangeExtension(file.FullName, ".json"), id); }
                catch (Exception ex)
                {
                    slot.Status = "incompatible: " + ex.Message;
                    LoaderRuntime.Log($"Skipped {file.Name}: {ex}");
                }
            }
            var visiting = new HashSet<Slot>();
            var visited = new HashSet<Slot>();
            foreach(var slot in Slots.Values)
                if(!slot.Status.StartsWith("incompatible") && !slot.Pinned && File.Exists(DisabledFile(slot)))slot.Status="disabled by user";
                else if(!slot.Status.StartsWith("incompatible") && (safe || offline))slot.Status=safe?"safe mode":"enabled on launch";
            if(!offline && !safe)foreach (var slot in Slots.Values) Load(slot);

            void Load(Slot slot)
            {
                if (slot.Status=="disabled by user" || visited.Contains(slot) || slot.Status.StartsWith("incompatible")) return;
                if (!visiting.Add(slot)) throw new InvalidDataException($"Dependency cycle through {slot.Id}");
                try
                {
                    foreach (var dependency in slot.Metadata.Requires.Keys)
                        if (Slots.TryGetValue(dependency, out var provider)) Load(provider);
                    if (DependencyProblem(slot) is { } problem) throw new InvalidDataException(problem);
                    var file = Path.Combine(folder.FullName, slot.Id + ".mod.dll");
                    Activate(slot, Prepare(slot, File.ReadAllBytes(file)));
                }
                catch (Exception ex)
                {
                    slot.Status = "failed: " + ex.Message;
                    LoaderRuntime.Log($"Skipped {slot.Id}.mod.dll: {ex}");
                }
                finally { visiting.Remove(slot); visited.Add(slot); }
            }
        }
    }

    private static string? DependencyProblem(Slot slot)
    {
        foreach (var (id, minimum) in slot.Metadata.Requires)
        {
            if (!Slots.TryGetValue(id, out var provider) || provider.Running == null)
                return $"Enable required mod {id} first.";
            if (provider.Metadata.Version < minimum) return $"Requires {id} >= {minimum}.";
        }
        return null;
    }

    private static Instance Prepare(Slot slot, byte[] image)
    {
        var space = slot.Pinned ? null : new ModSpace(slot.Id);
        try
        {
            var assembly = space == null
                ? AssemblyLoadContext.Default.LoadFromAssemblyPath(slot.Path)
                : LoadImage(space,slot,image);
            var entry = assembly.GetExportedTypes().Single(t => !t.IsAbstract && typeof(IMod).IsAssignableFrom(t));
            return new(ModHost.Create(slot.Id, LoaderRuntime.Log, slot.Path, slot.Metadata), (IMod)Activator.CreateInstance(entry)!, space, image);
        }
        catch { space?.Unload(); throw; }
    }

    private static void Activate(Slot slot, Instance next)
    {
        try { next.Mod.OnLoad(next.Context); }
        catch { Release(next); throw; }
        lock (Events)
        {
            slot.Running = next;
            slot.Status = "enabled";
            Active.Add(next.Context);
            RefreshPackages();
            foreach (var name in Assemblies.ToArray()) next.Context.Notify(name);
            if (world != null) next.Context.Transition(world, true);
        }
    }

    private static void Stop(Slot slot)
    {
        if (slot.Running is not { } old) return;
        WorldInfo? previous;
        lock (Events)
        {
            Active.Remove(old.Context);
            RefreshPackages();
            previous = world;
            slot.Running = null;
            slot.Status = "disabled";
        }
        Release(old, previous);
    }

    private static void Release(Instance instance, WorldInfo? previous = null)
    {
        var context = instance.Context;
        context.Stop();
        CommandRegistry.RemoveOwner(context);
        if (previous != null) context.Transition(previous, false);
        try { instance.Mod.OnUnload(); }
        catch (Exception ex) { context.Log($"OnUnload failed: {ex}"); }
        try { (instance.Mod as IDisposable)?.Dispose(); }
        catch (Exception ex) { context.Log($"Dispose failed: {ex}"); }
        instance.Space?.Unload();
    }

    internal static string Manage(string[] args, CancellationToken token,byte[]? verifiedImage=null)
    {
        lock (Operations)
        {
            token.ThrowIfCancellationRequested();
            if (closing) return "SE2ML is shutting down.";
            var action = args.Length == 0 ? "list" : args[0].ToLowerInvariant();
            if (action == "list" && args.Length <= 1)
                return string.Join(Environment.NewLine, Slots.Values.Select(s =>
                    $"{s.Id,-24} {s.Status}" + (s.Pinned ? " (console)" : "") +
                    (s.Metadata == Manifest.Legacy ? "" : $" v{s.Metadata.Version}")));
            if (args.Length < 2 || action is not ("enable" or "disable" or "reload"))
                return "Usage: mods list | mods enable <id> | mods disable <id> | mods reload <id>";
            var id = string.Join(' ', args[1..]);
            if (!Slots.TryGetValue(id, out var slot)) return $"Unknown mod '{id}'. Try mods list.";
            if (slot.Pinned) return "DevConsole stays enabled to manage mods.";
            if (slot.Status.StartsWith("incompatible")) return slot.Status;
            if (action != "disable" && DependencyProblem(slot) is { } issue) return issue;
            if (action != "enable" && Slots.Values.FirstOrDefault(s => s.Running != null &&
                s.Metadata.Requires.ContainsKey(id)) is { } dependent)
                return $"Disable {dependent.Id} first. It depends on {id}.";
            if (DebugBusy(slot.Id)) return DebugHold;
            var running = slot.Running;
            if (action == "disable")
            {
                if (running == null) return $"{slot.Id} is already inactive.";
                Persist(slot,false);
                Stop(slot);
                return $"{slot.Id} disabled.";
            }
            if (running != null && action == "enable") return $"{slot.Id} is already enabled.";
            if (running == null && action == "reload") return $"Use mods enable {slot.Id} first.";
            Instance candidate;
            try
            {
                var manifest = Manifest.Read(Path.ChangeExtension(slot.Path, ".json"), slot.Id);
                if (!slot.Metadata.Matches(manifest)) return "Version or dependencies changed. Restart SE2 to apply the manifest.";
                candidate = Prepare(slot, verifiedImage ?? File.ReadAllBytes(slot.Path));
            }
            catch (Exception ex)
            {
                LoaderRuntime.Log($"Cannot load {slot.Path}: {ex}");
                return $"{slot.Id} load failed. " + (running != null ? "Original still running. " : "") + ex.Message;
            }
            Stop(slot);
            try
            {
                if(running==null) Persist(slot,true);
                Activate(slot, candidate);
                return $"{slot.Id} {(running == null ? "enabled" : "reloaded")}.";
            }
            catch (Exception ex)
            {
                if(running==null)Persist(slot,false);
                slot.Status = "failed";
                LoaderRuntime.Log($"Cannot start {slot.Id}: {ex}");
                if (running != null)
                {
                    try
                    {
                        Activate(slot, Prepare(slot, running.Image));
                        return $"{slot.Id} reload failed. Previous DLL restarted. {ex.Message}";
                    }
                    catch (Exception rollback) { LoaderRuntime.Log($"Restore failed for {slot.Id}: {rollback}"); }
                }
                return $"{slot.Id} failed to start. {ex.Message}";
            }
        }
    }

    internal static ModContext[] Contexts() { lock (Events) return Active.ToArray(); }

    internal static string[] Names() { lock (Events) return Active.Select(m => m.Id).ToArray(); }

    internal static void AttachStorage(string key)
    {
        lock (Events)
        {
            if (world == null || world.StorageId != null) return;
            world = world with { StorageId = key };
            LoaderRuntime.Log("World storage attached");
            foreach (var context in Active) context.AttachStorage(world);
        }
    }

    internal static void Transition(WorldInfo session, bool loaded)
    {
        lock (Events)
        {
            var notice = loaded ? session : world ?? session;
            world = loaded ? session : null;
            foreach (var context in Active) context.Transition(notice, loaded);
        }
    }

    internal static void Publish(BlockInfo block, bool added)
    {
        lock (Events) foreach (var context in Active) context.NotifyBlock(block, added);
    }

    internal static void Dispatch(Action<ModContext> publish)
    {
        lock (Events)
            if (world != null)
                foreach (var context in Active) publish(context);
    }

    internal static void Observe(string name)
    {
        lock (Events)
            if (Assemblies.Add(name)) foreach (var context in Active) context.Notify(name);
    }

    internal static void Shutdown()
    {
        lock (Operations)
        {
            closing = true;
            foreach (var context in Contexts().Reverse()) Stop(Slots[context.Id]);
        }
    }
}
