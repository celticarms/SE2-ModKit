using System.Collections.Immutable;
namespace SE2ML;

internal sealed partial class GameplayWorld
{
    internal override async Task Survey(long block, double range, CancellationToken ct)
    {
        Target(block);
        LiveStation.PublishSurvey([]);
        var samples = await api.ScanOreAsync(Location(block), range, ct);
        LiveStation.PublishSurvey(samples);
        api.Log($"Survey {block}: " + string.Join(", ", samples.Take(12).Select(s => $"{s.Name} {s.Distance:F2} m")));
    }
}
