namespace SE2ML;

// UI elements keep values and IDs only. Never root a mod delegate in a window.
internal sealed record TerminalRow(Guid Id, string Owner, string Label, string Kind, int Min, int Max, int Value)
{
    internal string? Tab { get; init; }
    internal TerminalField? Field { get; init; }
}

internal static class TerminalService
{
    internal static long Revision => TerminalControls.Revision;
    internal static TerminalRow[] Describe(long id)
    {
        var rows = new List<TerminalRow>();
        foreach (var context in ModManager.Contexts())
        {
            if (context.Block(id) is not { } block || context.WorldStopping.IsCancellationRequested) continue;
            foreach (var binding in context.Terminal.Snapshot())
            {
                try
                {
                    if (binding.Visible?.Invoke(block) == false) continue;
                    var info = binding.Info;
                    var value = Math.Clamp(binding.Read?.Invoke(block) ?? 0, info.Min, info.Max);
                    rows.Add(new(info.Id, context.Id, info.Label, info.Kind, info.Min, info.Max, value));
                }
                catch (Exception ex) { context.Log($"Terminal read failed: {ex.Message}"); }
            }
            foreach(var panel in context.Terminal.Panels())
            {
                try
                {
                    foreach(var f in panel.Read(block))
                        rows.Add(new(panel.Id,context.Id,f.Label,f.Kind.ToString().ToLowerInvariant(),f.Min,f.Max,f.Value)
                            {Field=f,Tab=panel.Tab});
                }
                catch(Exception ex) { context.Log($"Terminal panel failed: {ex.Message}"); }
            }
        }
        return rows.ToArray();
    }

    internal static Task Apply(long id, TerminalRow row, TerminalEdit edit, CancellationToken token)
    {
        if(row.Field==null) return Apply(id,row.Id,edit.Value,token);
        foreach(var context in ModManager.Contexts())
        {
            if(context.Id!=row.Owner) continue;
            var panel=context.Terminal.Panels().SingleOrDefault(p=>p.Id==row.Id);
            if(panel==null || context.Block(id) is not { } block) continue;
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,context.WorldStopping);
            panel.Apply(block,row.Field,edit,linked.Token);
            return Task.CompletedTask;
        }
        throw new InvalidOperationException("Panel unloaded. Reopen the terminal.");
    }

    internal static async Task Apply(long id, Guid control, int value, CancellationToken token)
    {
        foreach (var context in ModManager.Contexts())
        {
            var binding = context.Terminal.Snapshot().FirstOrDefault(c => c.Info.Id == control);
            if (binding == null) continue;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.WorldStopping);
            linked.Token.ThrowIfCancellationRequested();
            if (context.Block(id) is not { } block || binding.Visible?.Invoke(block) == false)
                throw new InvalidOperationException("Block unavailable.");
            if (value < binding.Info.Min || value > binding.Info.Max) throw new ArgumentOutOfRangeException(nameof(value));
            await binding.Apply(block, value, linked.Token).ConfigureAwait(false);
            return;
        }
        throw new InvalidOperationException("Control unloaded. Reopen the terminal.");
    }
}
