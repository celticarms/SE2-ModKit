using SE2ML;

public sealed class Entry : SE2Mod
{
    private volatile HudWindow? editor;
    private sealed class MachineMonitor(Block block, Action<string> log) : IBlockComponent
    {
        private int? last;
        public void Update(ClientFrame frame)
        {
            int count=block.Sample().Queue.Length;
            if(last!=count) log($"Machine #{block.Id} queue entries {count}");
            last=count;
        }
        public void Dispose() { }
    }
    private sealed record Route(InventoryKey Left, InventoryKey Right);
    private volatile Route? route;
    private volatile HudWindow? transfers;
    private int pinRequested;
    private volatile bool panelEnabled;
    private volatile bool hudEnabled = true;

    protected override void OnLoad()
    {
        Api.RegisterDebugger(Api.Id+"-debug");
        Api.Terminal.RegisterTab("Diagnostics", block =>
        {
            var sample=block.Sample();
            return [
                new(new("links", $"Conveyor links {sample.Connections.Length}", TerminalKind.Label)),
                new(new("queue", $"Queue entries {sample.Queue.Length}", TerminalKind.Label)),
                new(new("edit", $"Editable {block.CanEditProperties}", TerminalKind.Label))
            ];
        });
        Api.Terminal.GlobalButton("Monitor", () =>
        {
            if(editor?.TryOpen()!=true) Api.Log("Monitor already in use or unavailable.");
        });
        Api.Terminal.RegisterPanel(block =>
        {
            if(!block.Info.HasInventory || Api.Session?.LocalPlayerId is not long viewer) return [];
            var access = block.Allows(viewer, PlayerPermission.EditProperties) ? "Unrestricted" : "Limited or unknown";
            return [new TerminalWidget(new TerminalField("access", access, TerminalKind.Label))];
        });
        Api.Terminal.Button("Open monitor", (block, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (editor?.TryOpen() != true) throw new InvalidOperationException("Monitor unavailable");
            return Task.CompletedTask;
        }, block => block.Info.HasInventory);
        if (Api.RegisterCommand(Api.Id, "Cargo and refinery activity [grid ID] or builder or hud/panel on|off or pin or edit or move <source ID> <destination ID>",
                (args, _) => Task.FromResult(Report(args))) == null)
            Api.Log("Command name already taken.");
    }

    protected override void OnWorldLoaded(WorldInfo world)
    {
        Api.WorldAction("Ctrl+F6  Monitor",new(0x75,Ctrl:true),block=>block.Info.HasInventory,
            block=>editor?.TryOpen());
        Api.RegisterBlockComponent(b=>b.HasProduction,block=>new MachineMonitor(block,Api.Log),60);
        // The player identity can become visible before the symmetry preference arrives.
        HudLabel? label = null;
        string? previous = null;
        Api.OnPlacementChanged(state =>
        {
            var status = DescribeTool(state);
            if (status != previous) Api.Log(status);
            previous = status;
            label = null;
            if (state is { Active: true } tool)
            {
                var name = Api.GetPlacementPreview()?.BlockName ?? (tool.Pasting ? "Paste" : "Build");
                var color = tool.CanPlace switch
                {
                    true => new HudColor(115, 255, 175),
                    false => new HudColor(255, 167, 109),
                    null => HudColor.White
                };
                label = new($"{name}  |  {tool.DescribeValidation()}", color);
            }
        });
        Api.AddHudOverlay(_ => hudEnabled ? label : null);
        Interlocked.Exchange(ref pinRequested, 0);
        float distance = 20;
        string caption = "Pin";
        var accent = new HudColor(94, 229, 205);
        InventoryItemSnapshot[] stacks = [];
        string[][] containers = [];
        bool showMass = true;
        IDisposable? shortcut = null;
        IDisposable? terminalShortcut = null;
        var window = Api.CreateHudWindow("monitor", "Monitor settings")
            .Tab("Settings")
            .BindSlider("pin.distance", "Range (m)", 5, 100, distance, value => distance = value)
            .Tooltip("Distance for the next camera pin")
            .BindDropdown("pin.color", "Color", ["Mint", "Amber", "Ice"], 0, index => accent = index switch
            {
                1 => new HudColor(255, 189, 79),
                2 => new HudColor(138, 196, 255),
                _ => new HudColor(94, 229, 205)
            })
            .BindTextField("pin.label", "Pin label", caption, value => caption = value)
            .BindCheckbox("cargo.mass", "Panel mass", true, value => showMass = value)
            .BindKey("monitor.shortcut", "Shortcut", new KeyChord(0x76, Ctrl: true), key =>
            {
                shortcut?.Dispose();
                terminalShortcut?.Dispose();
                shortcut = Api.RegisterKeybinding(key, () =>
                {
                    if (editor?.TryOpen() == true) Api.ShowNotification("Monitor opened");
                });
                if (key.Ctrl || key.Alt)
                    terminalShortcut = Api.RegisterTerminalShortcut(key, _ => editor?.TryOpen());
            })
            .ContextMenu(() => [new HudMenuItem("Hide panel", () => editor?.Confirm("Hide the refinery panel?", () => panelEnabled = false))])
            .Tab("Inventory")
            .Inventory(() => Volatile.Read(ref stacks))
            .Tab("Cargo")
            .Table(["Block ID", "Mass kg", "Limit kg"], () => Volatile.Read(ref containers));
        editor = window;
        route = null;
        transfers = Api.CreateHudWindow("transfer", "Cargo transfer").InventoryTransfer(() =>
        {
            var pair = route;
            return pair == null ? default : (pair.Left, pair.Right);
        });

        Api.OnNativeTerminalChanged(state => Api.Log(state == null ? "Terminal closed" :
            $"Terminal {state.Page} | Interacted block {state.BlockId}"));
        window.RegisterSettings();
        ActivitySnapshot? latest = null;
        WorldPoint? pin = null;
        Api.AddHud(ui =>
        {
            if (!hudEnabled || !panelEnabled) { pin = null; return; }
            var sample = Volatile.Read(ref latest);

            float x = Math.Max(8, ui.Frame.Gui.Width - 416);
            float y = ui.Frame.Gui.Height * .23f;
            ui.Panel(new(x, y, 380, 166), accent);
            ui.Icon(new(x + 28, y + 26), HudIcon.Power, accent);
            ui.Label(new(x + 50, y + 13), showMass && sample != null ? $"REFINERIES   {sample.CargoMassKg:0} kg" : "REFINERIES", accent);
            int total = sample?.Refineries ?? 0, running = sample?.WorkingRefineries ?? 0;
            ui.Label(new(x + 20, y + 48), sample == null ? "Sampling..." : $"{running} of {total} working", HudColor.White);
            ui.Progress(new(x + 20, y + 82, 340, 9), total == 0 ? 0 : (double)running / total, accent);
            var keys = ui.Frame.Keys;
            bool ctrl = keys.Down(17) || keys.Down(162) || keys.Down(163);
            bool clicked = ui.Button(new(x + 20, y + 108, 340, 40), window.IsOpen ? "Editing settings" : pin == null ? "[F7] Pin view" : "[F7] Clear pin", ctrl ? 0 : 0x76);
            if (Interlocked.Exchange(ref pinRequested, 0) != 0 || clicked)
            {
                if (pin != null) pin = null;
                else if (ui.Frame.Session.Camera is { World: var m })
                    pin = new(m.M41 - distance*m.M31, m.M42 - distance*m.M32, m.M43 - distance*m.M33);
            }
            if (pin is { } point) ui.Marker(point, caption, accent);
        });
        // More grids can arrive after this callback. Compare fresh samples until world exit.
        Api.WatchChanges(TimeSpan.FromSeconds(5), () =>
        {
            var cargo = Api.FindBlocks(new BlockQuery { Kind = DeviceKind.Cargo, HasInventory = true })
                .OrderBy(block => block.Id).Select(block => (block.Id, Slots: block.Inventories)).ToArray();
            Volatile.Write(ref containers, cargo.Select(c => new[]
            {
                c.Id.ToString(),
                c.Slots.IsEmpty ? "-" : c.Slots.Sum(i => i.Mass).ToString("0.##"),
                c.Slots.IsEmpty ? "-" : c.Slots.Sum(i => i.MassLimit).ToString("0.##")
            }).ToArray());
            Volatile.Write(ref stacks, cargo.SelectMany(c => c.Slots).SelectMany(slot => slot.Items)
                .OrderBy(item => item.Name).ToArray());
            return Api.GetActivity();
        }, sample =>
        {
            Volatile.Write(ref latest, sample);
            if (sample != null) Api.Log(Format(sample));
        });
    }

    private static string DescribeTool(PlacementState? state)
    {
        if (state is not { } tool) return "Builder unavailable";
        string mode = !tool.Active ? "idle" : tool.Pasting ? "paste" : "active";
        string symmetry = tool.WaitingForPlayerData ? "syncing" :
            tool.Symmetry switch { true => "on", false => "off", null => "unknown" };
        return $"Builder {mode} | Symmetry {symmetry}";
    }

    private string Report(string[] args)
    {
        if (args.Length == 3 && args[0].Equals("move", StringComparison.OrdinalIgnoreCase))
        {
            var view = transfers;
            if (view == null || Api.World == null) return "Load a world first";
            if (!long.TryParse(args[1], out long a) || !long.TryParse(args[2], out long b) || a == b)
                return "Choose two different cargo block IDs";
            var left = Api.GetInventories(a).FirstOrDefault();
            var right = Api.GetInventories(b).FirstOrDefault();
            if (left == null || right == null || Api.GetDevice(a)?.Kind != DeviceKind.Cargo ||
                Api.GetDevice(b)?.Kind != DeviceKind.Cargo) return "Choose two sampled cargo blocks";
            if (view.IsOpen) return "Close the transfer window first";
            route = new(left.Key, right.Key);
            return view.TryOpen() ? "Drag or right-click a stack, select the quantity, then confirm." : "Editor unavailable";
        }
        if (args.Length == 1 && args[0].Equals("edit", StringComparison.OrdinalIgnoreCase))
        {
            var window = editor;
            if (window == null) return "Load a world first";
            if (window.IsOpen) { window.Close(); return "Editor closed"; }
            if (!window.TryOpen()) return "Editor unavailable or already in use";
            panelEnabled = hudEnabled = true;
            return "Return to the game to edit. Use X or repeat the command to close.";
        }
        if (args.Length == 1 && args[0].Equals("pin", StringComparison.OrdinalIgnoreCase))
        {
            if (Api.Session?.Camera == null) return "No camera available";
            hudEnabled = panelEnabled = true;
            Interlocked.Exchange(ref pinRequested, 1);
            return "Pin toggle queued";
        }
        if (args.Length == 2 && args[0].Equals("panel", StringComparison.OrdinalIgnoreCase) &&
            args[1].ToLowerInvariant() is "on" or "off")
        {
            panelEnabled = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
            return panelEnabled ? "Panel on" : "Panel off";
        }
        if (args.Length == 2 && args[0].Equals("hud", StringComparison.OrdinalIgnoreCase) &&
            args[1].ToLowerInvariant() is "on" or "off")
        {
            hudEnabled = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
            return hudEnabled ? "Placement HUD on" : "Placement HUD off";
        }
        if (args.Length == 1 && args[0].Equals("builder", StringComparison.OrdinalIgnoreCase))
        {
            static string Cell(GridCell? c) => c is { } p ? $"({p.X}, {p.Y}, {p.Z})" : "-";
            var preview = Api.GetPlacementPreview();
            var status = DescribeTool(preview?.State);
            if (preview is not { State.Active: true } placement) return status;
            var tool = placement.State;
            return $"{status} | {placement.BlockName ?? "Block"} | Definition {tool.DefinitionId?.ToString() ?? "-"}" +
                $"\nGrid {tool.GridId?.ToString() ?? "-"} {placement.GridName} | Hit {Cell(placement.Face?.Intersected)}" +
                $" | Normal {Cell(placement.Face?.Normal)} | Cell {Cell(tool.Cell)}" +
                $"\nVisible {placement.Visible} | Can place {tool.CanPlace?.ToString() ?? "unknown"} | {tool.DescribeValidation()}";
        }
        long? grid = null;
        if (args.Length > 0)
        {
            if (args.Length != 1 || !long.TryParse(args[0], out var id) || id <= 0)
                return $"Usage: {Api.Id} [positive grid ID | builder | hud on/off | panel on/off | pin | edit]";
            grid = id;
        }
        return Api.GetActivity(grid) is { } sample ? Format(sample) : "Load a world first.";
    }

    private static string Format(ActivitySnapshot s) =>
        $"Cargo blocks {s.CargoBlocks} | Sampled cargo {s.CargoMassKg:0.##} kg | Working refineries {s.WorkingRefineries}" +
        $" of {s.Refineries} | Sampled {s.SampledCargoBlocks}/{s.CargoBlocks} cargo blocks | Capacity {s.CargoCapacityKg:0.##} kg";
}
