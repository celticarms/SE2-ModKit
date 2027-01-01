# SE2API

**0.36.0 breaking change.** Fleet, dispatch and waypoint commands are now supplied by optional SDK examples. See [script library registration and C# migration](../SCRIPTING.md#write-a-script-library).

The public C# API for SE2ML. Build this project with the .NET 9 SDK. It depends only on .NET. The namespace and assembly name remain SE2ML to preserve existing mods and project references.

New mods can derive from SE2Mod and override OnLoad, OnWorldLoaded, OnWorldUnloaded and OnUnload. Direct IMod implementations can subscribe to the same lifecycle through ModContext. Compile against one API version and declare the required minimum in your mod manifest. The host provides SE2ML.dll at runtime.

```csharp
using SE2ML;

public sealed class CargoReport : SE2Mod
{
    protected override void OnWorldLoaded(WorldInfo world)
    {
        var cargo = Api.FindBlocks(new BlockQuery { Kind = DeviceKind.Cargo, HasInventory = true });
        var mass = cargo.SelectMany(b => b.Inventories).Sum(i => i.Mass);
        Api.Log($"Sampled cargo across {cargo.Length} blocks weighs {mass} kg");
    }
}
```

Inventory samples may arrive after world load. For ongoing monitoring, listen to Api.InventoryChanged or schedule work with Api.Every. Use the SE2SDK template for a ready-to-build mod with an F8 command and manifest.

For a local package reference to SE2ML.SE2API, use version 0.36.2-alpha and exclude runtime assets. Ship your own mod DLL and manifest. Keep the host DLL out of the Mods directory.
