namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Live per-world shuttle assignments, mining demand and freight progress.</summary>
    public HudWindow CreateFleetDashboard(string id = "fleet")
    {
        string[][] ships = [], ore = [], freight = [];
        var window = new HudWindow(this, id, "Fleet dispatch", 940)
            .Tab("Shuttles").Table(["Ship", "Refinery grid", "State", "Load / fuel"], () => Volatile.Read(ref ships))
            .Tab("Mining").Table(["Order", "Ore", "Priority", "Mined / due kg"], () => Volatile.Read(ref ore))
            .Tab("Freight").Table(["Job", "Ship", "Dock", "Rank / state"], () => Volatile.Read(ref freight));
        window.Tab("Dispatch");
        foreach (var ship in MiningShuttles)
        {
            var panel = ship.Terminal;
            var state = ReadDispatch(panel);
            window.Checkbox("Hold " + panel.Grid, state.Paused,
                value => SetDispatch(panel, ReadDispatch(panel) with { Paused = value }));
            window.Slider("Rank " + panel.Grid, 0, 100, state.Priority ?? 50,
                value => SetDispatch(panel, ReadDispatch(panel) with { Priority = (int)Math.Round(value) }));
        }
        window.AttachRefresh(Every(TimeSpan.FromSeconds(1), token =>
        {
            if (!window.IsOpen) return Task.CompletedTask;
            string Item(Guid item) => RecipeCatalog.Items.GetValueOrDefault(item)?.DisplayName ?? item.ToString();
            Volatile.Write(ref ships, MiningShuttles.Select(s => new[]{s.Pilot.Grid,s.Refinery.Grid,(ReadDispatch(s.Terminal).Paused ? "Hold " : s.Duty == null ? "" : "Auto ") + s.Status +
                (s.Mission is { } m ? $" · {m.Remaining} left" : ""),
                $"{s.Trip?.Stops.FirstOrDefault()?.Amount??0} {Item(s.Ore)}"+(s.Care==null?"":$" / {s.Care.Percent}%")}).ToArray());
            Volatile.Write(ref ore, MiningOrders.OrderByDescending(j => j.Priority).Select(j => new[]{
                j.Name,Item(j.Item),j.Priority.ToString(),$"{j.MinedKg} / {j.RemainingKg}"}).ToArray());
            Volatile.Write(ref freight, FleetJobs.OrderByDescending(j => j.Priority).Select(j => new[]{
                j.Name,j.Terminal?.Grid??"-",j.Peer.Grid,$"{j.Priority} / {j.Status}"}).ToArray());
            return Task.CompletedTask;
        }));
        return window;
    }
}
