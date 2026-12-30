using System.Text;
using SE2ML;

namespace SE2ML.Tools;

internal sealed class Commands(ModContext api)
{
    internal Action<long, string, TerminalRow[]>? OpenTerminal;
    private const string BuiltInHelp = """
        inspect              Block under the crosshair
        terminal [id]        Mod controls for terminal, aim or ID
        inspect 4787         Inspect a block by session ID
        blocks refinery      Find blocks by name or component
        blocks 1 refinery    Limit search to grid 1
        grids                List grids and block counts
        inventory 4787       List inventory slots and contents
        settings             Open in-game mod settings
        mods list            Show enabled, disabled and failed mods
        mods disable <id>    Stop a mod until enabled or game restart
        mods enable <id>     Start a mod in the current world
        mods reload <id>     Replace a running mod from disk
        chat <text>          Submit a local message or /command to mods
        clear                Clear output
        help                 Show this guide

        F8  toggle     Esc  hide     ↑ ↓  history
        """;

    public static string Help
    {
        get
        {
            var mods = CommandRegistry.Help();
            return BuiltInHelp + (mods.Length == 0 ? "" : "\n\nMod commands\n" + string.Join("\n", mods));
        }
    }

    public async Task<string> Execute(string line, CancellationToken token = default)
    {
        var args = line.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if (args.FirstOrDefault()?.Equals("/se2ml",StringComparison.OrdinalIgnoreCase) == true) args = args[1..];
        string Name(BlockInfo b) => b.Properties?.Name ?? b.ComponentType;
        var result = new StringBuilder();
        switch (args.FirstOrDefault()?.ToLowerInvariant())
        {
            case null: case "help":
                if (args.Length == 2 && CommandRegistry.Help(args[1]) is [var usage]) return usage;
                return Help;
            case "chat":
            {
                int start=line.IndexOf(args[0],StringComparison.OrdinalIgnoreCase)+args[0].Length;
                return ChatAccess.QueueFromConsole(api,line[start..].Trim(),token);
            }
            case "settings":
                return api.OpenModSettings() ? "Return to the game to choose a mod." : "Load a world with registered settings and close other editors first.";
            case "mods":
                return await Task.Run(() =>
                {
                    var response = ModManager.Manage(args[1..], token);
                    if (args.Length > 2) api.Log($"Manager {string.Join(' ', args)} => {response}");
                    return response;
                }, token);
            case "terminal":
            {
                if(args.Length==2 && args[1].Equals("open",StringComparison.OrdinalIgnoreCase))
                    return await api.OpenCharacterTerminalAsync() ? "Character terminal opened." : "Terminal unavailable.";
                if (args.Length > 2 || (args.Length == 2 && !long.TryParse(args[1], out _)))
                    return "Usage: terminal [open|block ID]";
                var current=api.Frame;
                var target = args.Length == 2 ? api.GetBlock(long.Parse(args[1])) :
                    current?.Gui.TerminalOpen==true ?
                        current.Session.InteractedBlockId is long blockId ? api.GetBlock(blockId) : null
                        : (await api.InspectAsync())?.Block;
                if (target == null) return "No block found.";
                var rows = await Task.Run(() => TerminalService.Describe(target.Id), token);
                token.ThrowIfCancellationRequested();
                if (rows.Length == 0) return "No mod controls for this block.";
                OpenTerminal?.Invoke(target.Id, Name(target), rows);
                return $"{rows.Length} controls for {Name(target)} #{target.Id}";
            }
            case "grids":
                foreach (var group in api.GetBlocks().GroupBy(b => b.GridId).OrderBy(g => g.Key))
                    result.AppendLine($"Grid {group.Key,4}    {group.Count(),6:N0} blocks    {group.Count(b => b.HasProduction),3} production");
                return result.Length == 0 ? "No local world loaded." : result.ToString();
            case "blocks":
                long grid = 0;
                bool filter = args.Length > 1 && long.TryParse(args[1],out grid);
                var query = string.Join(' ',args.Skip(filter ? 2 : 1));
                var matches = api.GetBlocks().Where(b => (!filter || b.GridId == grid) &&
                    (Name(b).Contains(query,StringComparison.OrdinalIgnoreCase) ||
                    b.ComponentType.Contains(query,StringComparison.OrdinalIgnoreCase))).OrderBy(b => b.Id).ToArray();
                result.AppendLine($"{matches.Length:N0} matches   /   ID       Grid    Block");
                foreach (var b in matches.Take(60))
                    result.AppendLine($"              {b.Id,7}   {b.GridId,5}    {Name(b)}");
                if (matches.Length > 60) result.AppendLine("Showing first 60. Narrow the search by grid or name.");
                return result.ToString();
            case "inventory":
                if (args.Length != 2 || !long.TryParse(args[1],out var owner)) return "Usage: inventory <block ID>";
                foreach (var inventory in (await api.ReadInventoriesAsync()).Where(i=>i.Key.BlockId==owner))
                {
                    result.AppendLine($"{inventory.Block}    slot {inventory.Key.Index}    {inventory.Connected.Length} connected");
                    if (inventory.Items.Length == 0) result.AppendLine("  Empty");
                    foreach (var item in inventory.Items) result.AppendLine($"  {item.Amount,10}  {item.Name}");
                }
                return result.Length == 0 ? "No inventory found for this ID." : result.ToString();
            case "inspect":
                long? id = null;
                if (args.Length > 1)
                {
                    if (args.Length != 2 || !long.TryParse(args[1],out var key)) return "Usage: inspect [block ID]";
                    id = key;
                }
                var hit = await api.InspectAsync(id);
                if (hit == null) return id == null ? "No grid block in sight within 100 m. Try blocks <name>." : "No block with that ID in this world.";
                var block = hit.Block;
                result.AppendLine($"{Name(block)}   #{block.Id}    /    {hit.GridName}   grid {block.GridId}");
                result.AppendLine($"{block.ComponentType}    {block.DefinitionId}");
                if (block.Properties is { } p)
                {
                    result.AppendLine($"Cells       ({p.Min.X}, {p.Min.Y}, {p.Min.Z}) to ({p.Max.X}, {p.Max.Y}, {p.Max.Z})");
                    result.AppendLine($"Build       {p.BuildProgress:P1}    Integrity {p.HealthIntegrity:P1}    Health {p.AbsoluteHealth:N2}");
                }
                if (hit.HasPower)
                {
                    var power = await api.ReadPowerAsync(block.Id);
                    result.AppendLine($"Power       Enabled {power.Enabled}    Working {power.Working}    Supplied {power.Supplied}");
                }
                if (block.HasProduction)
                {
                    var prod = await api.ReadProductionAsync(block.Id);
                    result.AppendLine($"Production  Speed {prod.Speed}×    Yield {prod.Yield}×    Crafting {prod.Crafting}");
                    result.AppendLine($"Demand      Rated {prod.RatedDemand}    Requested {prod.RequestedPower?.ToString() ?? "n/a"}    Flow {prod.CurrentFlow?.ToString() ?? "n/a"}");
                }
                return result.ToString();
            default: return await CommandRegistry.ExecuteAsync(args[0], args[1..], token);
        }
    }
}
