using SE2ML;

// Read-only. Run the mod's ID in the developer console.
public sealed class Entry : SE2Mod
{
    protected override void OnLoad() =>
        Api.RegisterCommand(Api.Id,"List terminal groups and available power actions",(_,_) =>
        {
            var report = new List<string>();
            foreach (var grid in Api.GetBlocks().Select(b => b.GridId).Distinct())
            foreach (var group in Api.GetTerminalGroups(grid))
            {
                int writable = group.Blocks.Count(id =>
                    Api.CanApplyTerminalOperation(id, TerminalOperation.PowerOn));
                report.Add($"{grid} / {group.Name} ({(group.Visible ? "visible" : "hidden")}) " +
                    $"{writable}/{group.Blocks.Length} allow PowerOn");
            }
            return Task.FromResult(report.Count == 0 ? "No terminal groups found." :
                string.Join(Environment.NewLine, report));
        });
}
