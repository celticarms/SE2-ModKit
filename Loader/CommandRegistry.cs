namespace SE2ML;

internal static class CommandRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BuiltIns = new(StringComparer.OrdinalIgnoreCase)
        { "chat", "terminal", "inspect", "blocks", "grids", "inventory", "settings", "mods", "clear", "help" };

    private sealed class Entry(ModContext owner, string name, string description,
        Func<string[], CancellationToken, Task<string>> handler) : IDisposable
    {
        internal readonly ModContext Owner = owner;
        internal readonly string Name = name;
        internal readonly string Description = description;
        internal readonly Func<string[], CancellationToken, Task<string>> Handler = handler;

        public void Dispose()
        {
            lock (Gate)
                if (Entries.GetValueOrDefault(Name) == this) Entries.Remove(Name);
        }
    }

    internal static IDisposable? Register(ModContext context, string name, string description,
        Func<string[], CancellationToken, Task<string>> handler)
    {
        var entry = new Entry(context, name, description, handler);
        lock (Gate)
        {
            if (context.Stopping.IsCancellationRequested) return null;
            if (!BuiltIns.Contains(name) && Entries.TryAdd(name, entry)) return entry;
        }
        context.Log($"Console command '{name}' is already taken.");
        return null;
    }

    internal static void RemoveOwner(ModContext context)
    {
        lock (Gate)
            foreach (var entry in Entries.Values.Where(e => e.Owner == context).ToArray()) entry.Dispose();
    }

    internal static string[] Help(string? name = null)
    {
        lock (Gate)
            return Entries.Values.Where(e => name == null || e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => $"{e.Name,-20} {e.Description}  [{e.Owner.Id}]").ToArray();
    }

    internal static async Task<string> ExecuteAsync(string name, string[] args, CancellationToken token)
    {
        Entry? entry;
        lock (Gate) entry = Entries.GetValueOrDefault(name);
        if (entry == null) return "Unknown command. Type help to list available commands.";
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, entry.Owner.Stopping);
        try
        {
            // A synchronous handler must not block the console message loop.
            return await Task.Run(() => entry.Handler(args, linked.Token), linked.Token).WaitAsync(linked.Token).ConfigureAwait(false)
                ?? string.Empty;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (entry.Owner.Stopping.IsCancellationRequested)
        {
            return $"{entry.Owner.Id} stopped.";
        }
        catch (Exception ex)
        {
            entry.Owner.Log($"Command {entry.Name} failed: {ex}");
            return $"[{entry.Owner.Id}] {entry.Name} failed: {ex.Message}";
        }
    }
}
