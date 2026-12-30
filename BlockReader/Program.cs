using Microsoft.Diagnostics.Runtime;
using System.Diagnostics;

if (args.Length != 1 || !int.TryParse(args[0], out var pid) ||
    Process.GetProcessById(pid).ProcessName is not ("SpaceEngineers2" or "LifecycleTests")) return 2;
using var target = DataTarget.AttachToProcess(pid, suspend:false);
using var runtime = target.ClrVersions.Single().CreateRuntime();
var grids = new Dictionary<ulong,int>();
var types = new Dictionary<ulong,bool>();
const string blockType = "Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockComponent";
int count = 0, skipped = 0;
foreach (var obj in runtime.Heap.EnumerateObjects())
{
    var type = obj.Type;
    if (type == null) continue;
    if (!types.TryGetValue(type.MethodTable, out var block))
    {
        for (var t = type; t != null; t = t.BaseType)
            if (t.Name == blockType) { block = true; break; }
        types[type.MethodTable] = block;
    }
    if (!block) continue;
    try
    {
        if (!obj.ReadField<bool>("_isBlockRegisteredInsideGrid")) continue;
        var grid = obj.ReadObjectField("<Grid>k__BackingField");
        var definition = obj.ReadObjectField("<Definition>k__BackingField");
        if (!grid.IsValid || !definition.IsValid) { skipped++; continue; }
        var guid = definition.ReadField<Guid>("<Guid>k__BackingField");
        if (guid == Guid.Empty) { skipped++; continue; }
        if (!grids.TryGetValue(grid.Address,out var id)) grids.Add(grid.Address,id = grids.Count+1);
        Console.WriteLine($"{id}|{guid}|{type.Name?.Split('.').Last()}");
        count++;
    }
    catch (Exception) { skipped++; }
}
Console.Error.WriteLine($"Captured {count} components on {grids.Count} grids, skipped {skipped}");
return 0;
