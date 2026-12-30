using System.Collections.Immutable;

namespace SE2ML;

/// <summary>A running SE2ML mod or a mod project mounted for this world. IDs can be nonnumeric.</summary>
public sealed record SessionMod(string Id,string Name,string Service,Version? Version=null)
{
    public ImmutableDictionary<string,Version> Requirements { get; internal init; } =
        ImmutableDictionary.Create<string,Version>(StringComparer.OrdinalIgnoreCase);
    public bool IsProject { get; internal init; }
    public bool IsDependency { get; internal init; }
    public Guid? ProjectId { get; internal init; }
    public Guid? PublishedId { get; internal init; }
    public ulong WorkshopId { get; internal init; }
    public string? DirectoryPath { get; internal init; }
    public string? DataPath => DirectoryPath==null ? null : Path.Combine(DirectoryPath,IsProject ? "Content" : "Data");
}

internal static class ProjectAccess
{
    internal static volatile SessionMod[] Projects=[];
    internal static volatile string? Content;
    internal static void Clear() { Projects=[]; Content=null; }
}

public sealed partial class ModContext
{
    internal SessionMod? Package { get; init; }
    public SessionMod ThisMod => Package ?? new(Id,Id,"SE2ML");
    /// <summary>Check active code packages without loading or starting a dependency.</summary>
    public bool HasMod(string id,Version? minimum=null) =>
        !JobStopping.IsCancellationRequested && Host?.ActiveMods().Any(m=>
            string.Equals(m.Id,id,StringComparison.OrdinalIgnoreCase) && (minimum==null || m.Version>=minimum))==true;
    public string? GameContentPath => JobStopping.IsCancellationRequested ? null : ProjectAccess.Content;

    // Only loose vanilla definitions and localization metadata are supported. No model,
    // texture or audio assets, Workshop packages, cache files or executable formats.
    private string? MetadataPath(string file)
    {
        if(GameContentPath is not { } root || string.IsNullOrWhiteSpace(file) || file.Length>1024 ||
            Path.IsPathRooted(file) || file.Contains(':') || file.Contains("DLC",StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return null;
        string[] parts=file.Replace('\\','/').Split('/');
        if(Path.GetExtension(parts[^1]).ToLowerInvariant() is not (".def" or ".loc-texts")) return null;
        var path=root;
        for(int i=0;i<parts.Length;i++)
        {
            var part=parts[i];
            if(part.Length==0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars())>=0) return null;
            path=Path.Combine(path,part);
            if(!(i==parts.Length-1 ? File.Exists(path) : Directory.Exists(path)) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        return path;
    }

    public bool HasGameMetadata(string file)=>MetadataPath(file)!=null;
    public Stream OpenGameMetadata(string file)=>
        File.OpenRead(MetadataPath(file) ?? throw new FileNotFoundException("No vanilla metadata file.",file));

    /// <summary>Snapshot of enabled code mods followed by mounted content mods. No subscription scan.</summary>
    public ImmutableArray<SessionMod> GetSessionMods()
    {
        if(WorldStopping.IsCancellationRequested) return [];
        var active=Host?.ActiveMods() ?? [];
        var list=ImmutableArray.CreateBuilder<SessionMod>();
        list.AddRange(active);
        if(!active.Any(m=>m.Id==Id)) list.Add(ThisMod);
        list.AddRange(ProjectAccess.Projects);
        return list.ToImmutable();
    }
}
