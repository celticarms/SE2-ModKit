namespace SE2ML;

/// <summary>Combined placement failures. None indicates a successful validation. Null means unavailable.</summary>
[Flags]
public enum PlacementFailure
{
    None=0, OccupiedCells=1, Collision=2, Terrain=4, MissingMountPoint=8,
    Distance=16, Ownership=32, PcuLimit=64, GameplayRules=128, Unsupported=256
}

public static class PlacementFeedback
{
    private static readonly (PlacementFailure Flag,string Label)[] labels =
    [
        (PlacementFailure.OccupiedCells,"Grid cells occupied"),
        (PlacementFailure.Collision,"Collision"),
        (PlacementFailure.Terrain,"Terrain in the way"),
        (PlacementFailure.MissingMountPoint,"No matching mount point"),
        (PlacementFailure.Distance,"Out of reach"),
        (PlacementFailure.Ownership,"Ownership restriction"),
        (PlacementFailure.PcuLimit,"PCU limit"),
        (PlacementFailure.GameplayRules,"Gameplay restriction"),
        (PlacementFailure.Unsupported,"Unsupported placement")
    ];

    /// <summary>English fallback labels. Use the flags directly for localized HUDs.</summary>
    public static string DescribeValidation(this PlacementState state)
    {
        if (!state.Active) return "Idle";
        if (state.CanPlace == true) return "Ready to place";
        if (state.CanPlace == null) return "Validation unavailable";
        if (state.Failures is not { } remaining || remaining == 0) return "Blocked";
        var parts = new List<string>();
        foreach (var (flag,label) in labels)
        {
            if ((remaining & flag) == 0) continue;
            parts.Add(label);
            remaining &= ~flag;
        }
        if (remaining != 0) parts.Add($"Unknown restriction (0x{(int)remaining:X})");
        return string.Join(" / ",parts);
    }

    /// <summary>Subscribe for this world. Return null or empty to hide the text.
    /// Coordinates are fractions of the viewport. Draws a centered label with a shadow.</summary>
    public static IDisposable AddHudOverlay(this ModContext api, Func<ClientFrame,HudLabel?> read,
        float x=.5f, float y=.68f)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (!(x >= 0 && x <= 1)) throw new ArgumentOutOfRangeException(nameof(x));
        if (!(y >= 0 && y <= 1)) throw new ArgumentOutOfRangeException(nameof(y));
        return api.OnClientFrame(frame =>
        {
            var gui=frame.Gui;
            if (!gui.HudVisible() ||
                read(frame) is not { } label || string.IsNullOrWhiteSpace(label.Text)) return;
            var px=x*gui.Width;
            var py=y*gui.Height;
            api.DrawHudText(label.Text,px+2,py+2,new(0,0,0,210),1f,HudAlignment.Center);
            api.DrawHudText(label.Text,px,py,label.Color,1f,HudAlignment.Center);
        });
    }
}

public readonly record struct HudLabel(string Text,HudColor Color);
