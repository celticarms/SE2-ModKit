using System.Collections.Immutable;
namespace SE2ML;

internal sealed partial class GameplayWorld
{
    internal override async Task Prospect(long drill, double radius, CancellationToken ct)
    {
        Target(drill);
        LiveStation.PublishSurvey([]);
        var ship = api.GetGrid(grid) ?? throw new InvalidOperationException("Missing ship.");
        var sites = await api.ProspectAsync(Location(drill), ship.Up, radius, ct);
        Target(drill);
        LiveStation.PublishSurvey(sites);
        api.Log($"Prospect {drill}: " + string.Join(", ", sites.Select(s => $"{s.Name} {s.Distance:F1} m")));
    }

}
