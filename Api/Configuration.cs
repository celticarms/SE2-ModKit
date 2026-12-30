using System.Security.Cryptography;
using System.Text;

namespace SE2ML;

/// <summary>Read-only client options. A missing value means that the service or setting was unavailable.</summary>
public sealed record ClientConfiguration
{
    public string? Culture { get; init; }
    public int? ScreenWidth { get; init; }
    public int? ScreenHeight { get; init; }
    public float? FieldOfView { get; init; }
    /// <summary>Live pointer sensitivity multiplier from the game's input preferences.</summary>
    public float? MouseSensitivity { get; init; }
    public float? UIBackgroundOpacity { get; init; }
    public bool? UIVisible { get; init; }
    public bool? HideCrosshairWithUI { get; init; }
    public float? SoundEffectsVolume { get; init; }
    public float? MusicVolume { get; init; }
    public string? TextureQuality { get; init; }
    public bool? ArmorBevel { get; init; }
}

public sealed partial class ModContext
{
    public ClientConfiguration? Configuration => Session?.Configuration;

    /// <summary>Mod-specific files shared by its local worlds.</summary>
    public ModFiles LocalFiles => new(FileRoot,"local",Id,null,Stopping);

    /// <summary>Files shared explicitly between mods on this installation.</summary>
    public ModFiles SharedFiles => new(FileRoot,"shared",null,null,Stopping);

    /// <summary>Mod-specific files bound to a single saved world.</summary>
    public ModFiles WorldFiles
    {
        get
        {
            var scope=session;
            if(scope==null || string.IsNullOrWhiteSpace(scope.World.StorageId))
                throw new InvalidOperationException("World files require a saved world.");
            return new(FileRoot,"world",Id,scope.World.StorageId,scope.Token);
        }
    }
    private string FileRoot => Host?.SettingsRoot ?? throw new InvalidOperationException("No settings host.");
}

/// <summary>Flat storage for text and binary files. File names are never treated as paths.</summary>
public sealed class ModFiles
{
    private readonly string directory;
    private readonly CancellationToken lifetime;
    internal ModFiles(string root,string scope,string? owner,string? world,CancellationToken lifetime)
    {
        static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        this.lifetime=lifetime;
        directory=Path.Combine(root,"Files",scope);
        if(owner!=null) directory=Path.Combine(directory,Key(owner.ToUpperInvariant()));
        if(world!=null) directory=Path.Combine(directory,Key(world));
    }

    private string FileFor(string name)
    {
        lifetime.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if(name.Length>240 || name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
            name.AsSpan().IndexOfAny("/\\:")>=0 || name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException("Expected a single file name.",nameof(name));
        // Prefix reserved device names too, keeping every accepted name distinct.
        string path=Path.Combine(directory,"f-"+name);
        if(new FileInfo(path).LinkTarget!=null) throw new IOException("Linked files are not supported.");
        return path;
    }

    public bool Exists(string name) => File.Exists(FileFor(name));
    public bool Delete(string name)
    {
        string path=FileFor(name);
        if(!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public Stream OpenRead(string name) => new FileStream(FileFor(name),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);

    /// <summary>Replaces this file. Dispose the stream when finished, including during mod unload.</summary>
    public Stream OpenWrite(string name)
    {
        string path=FileFor(name);
        Directory.CreateDirectory(directory);
        return new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read);
    }
}
