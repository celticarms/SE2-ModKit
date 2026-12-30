using System.Text.Json;
using System.Text.Json.Serialization;

namespace SE2ML;

internal sealed record Manifest(Version Version, Dictionary<string, Version> Requires)
{
    private sealed record FileData(string Id, string Version, string? MinApi, string? MaxApiExclusive,
        Dictionary<string, string>? Requires);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static Version Api => ScriptingApi.Version;
    internal static readonly Manifest Legacy = new(new Version(0, 0, 0), new());

    internal static Manifest Read(string file, string id)
    {
        if (!File.Exists(file)) return Legacy;
        return ParsePackage(File.ReadAllBytes(file),id);
    }

    internal static Manifest ParsePackage(byte[] json,string id)
    {
        var data = JsonSerializer.Deserialize<FileData>(json, Options)
            ?? throw new InvalidDataException("Empty mod manifest.");
        if (!string.Equals(data.Id, id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Manifest ID must match {id}.");
        if (data.MinApi != null && Api < Parse(data.MinApi) ||
            data.MaxApiExclusive != null && Api >= Parse(data.MaxApiExclusive))
            throw new InvalidDataException($"Incompatible with API {Api}.");
        var requires = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dependency, minimum) in data.Requires ?? [])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dependency);
            requires.Add(dependency, Parse(minimum));
        }
        return new(Parse(data.Version), requires);
    }

    internal bool Matches(Manifest other) => Version == other.Version && Requires.Count == other.Requires.Count &&
        Requires.All(pair => other.Requires.TryGetValue(pair.Key, out var version) && version == pair.Value);

    private static Version Parse(string text) =>
        System.Version.TryParse(text, out var v) && v.Build >= 0 && v.Revision < 0
            ? v : throw new InvalidDataException($"Expected major.minor.patch, got '{text}'.");
}
