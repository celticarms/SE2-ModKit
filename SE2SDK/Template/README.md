# StationMonitor

Open StationMonitor.csproj and edit Mod.cs. Run `dotnet build -c Release` with the .NET 9 SDK.

To deploy from this folder, use `dotnet build -c Release "-p:SE2Kit=C:\path\to\kit"` with your extracted kit path. This replaces the two files for the same mod ID. Alternatively, copy only the two files in `bin/Release/net9.0/Mods` to the loader's Mods folder with SE2 closed. Keep the API reference in lib for compilation and IntelliSense. The loader provides the runtime assembly.

Launch with SE2ML API 0.12 or later and DevConsole enabled. Open F8 and enter `StationMonitor` to see cargo and working refineries. The example reads cached samples. A new world's first report may precede the first inventory sample. Use `grids` then `StationMonitor 1` to filter by session grid ID. The watcher checks every five seconds and logs only the first sample and changes.

The ID in StationMonitor.mod.json must match the two file names. Keep the command name unique. Use one public mod entry point per assembly.

## Inspect placement

Enter `StationMonitor builder` in F8. The starter logs tool mode and symmetry changes. While holding a block, the command also reports the block and grid names, IDs, hit cell, face normal, placement cell, visibility and preview verdict when available. A syncing preference is unknown until the game supplies player data.

The starter shows a placement label while building. Green means ready, orange lists blocking reasons and white indicates unknown validation. In F8 use StationMonitor hud off or StationMonitor hud on. Reloading the mod restores the default on setting. The builder command includes the verdict even when the overlay is off.

### Refinery panel

Enter `StationMonitor panel on` in F8 to show the working refinery count across loaded grids. The bar shows the share working. Enter `StationMonitor pin` to show the panel and toggle a temporary marker 20 metres ahead of the camera. The point stays fixed in world space. F7 is the sample button shortcut when the game delivers keyboard input. The button also accepts left presses when SE2 provides a visible HUD cursor. Inputs are shared with the game. Use `StationMonitor panel off` to hide the panel and clear the marker. The panel starts off on mod load.

### Monitor settings

Run `StationMonitor edit` in F8 and close the console to give the editor focus. Drag the header, set the distance for the next pin, choose a color and type a label. Use X or repeat the command to close. Try `StationMonitor pin` to place or clear a marker. In a saved world the window position, pin range, color, label and Panel mass checkbox persist across reloads.

You can also type `settings` in F8 and hide the console. Choose StationMonitor in Mod settings. Use Inventory for individual cargo stacks and Cargo for container totals. Scroll with the wheel or click the scroll track. Samples refresh every five seconds. A dash means a missing reading. Use < Mods to switch editors. Only mods that register a window appear here. The shared menu leaves the refinery panel off until you enable it.

### Window and cargo tools

Resize the monitor with the bottom-right grip. Hover over Range for help. Search Inventory or Cargo and click a column header to sort. Ctrl+F7 requests the monitor. In the native terminal this shortcut queues it for return to gameplay. F8 and the command **terminal** open the companion controls for the interacted block. Choose Open monitor on a block with inventory.

For live moves, enter **StationMonitor move 123 456** in F8, replacing the numbers with two connected cargo block IDs from Cargo. This command opens their first inventories. Drag across or right-click a stack. Choose One, Half, All or type a quantity, then select Move. Cancel dismisses the request. The change affects the world. Scroll each pane independently. Close with X.

### Native controls and shortcuts

Run `terminal open` in F8, hide the console and expand **SE2ML / Mods** in the top right of the character terminal. Choose Monitor, then close the terminal. In Settings click Shortcut and press a new combination. The sample saves it per world. Use Ctrl or Alt to also enable the terminal shortcut. F8 and Escape are reserved. Right-click the monitor to hide the refinery panel with confirmation. The F8 editor command remains available.
