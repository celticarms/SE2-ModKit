using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using SE2ML;

namespace StudioManager;

internal record Asset(string Id,Version Version,string Url,string Digest,long Size)
{
    private static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(40),MaxResponseContentBufferSize=32*1024*1024};
    static Asset()=>Client.DefaultRequestHeaders.UserAgent.ParseAdd("SE2-ModKit/0.30");
    internal static async Task<Asset[]> Catalog(string repo,CancellationToken token,bool previews=false)
    {
        if(!Regex.IsMatch(repo,@"\A[A-Za-z0-9-]+/[A-Za-z0-9_][A-Za-z0-9_.-]*\z") || repo.Length>150)
            throw new ArgumentException("Enter a public GitHub owner/repository.");
        using var json=JsonDocument.Parse(await Client.GetByteArrayAsync("https://api.github.com/repos/"+repo+"/releases?per_page=30",token));
        var packages=new List<Asset>();
        foreach(var release in json.RootElement.EnumerateArray()){
            if(release.GetProperty("draft").GetBoolean() || !previews && release.GetProperty("prerelease").GetBoolean())continue;
            foreach(var item in release.GetProperty("assets").EnumerateArray()){
                var match=Regex.Match(item.GetProperty("name").GetString()!,@"^([A-Za-z][A-Za-z0-9_]*)-(\d+\.\d+\.\d+)\.se2mod$");
                if(!match.Success || !item.TryGetProperty("digest",out var hash) || hash.GetString() is not string digest ||
                   !Regex.IsMatch(digest,"^sha256:[0-9a-f]{64}$"))continue;
                string url=item.GetProperty("browser_download_url").GetString()!;
                if(!url.StartsWith($"https://github.com/{repo}/releases/download/",StringComparison.OrdinalIgnoreCase))continue;
                packages.Add(new(match.Groups[1].Value,Version.Parse(match.Groups[2].Value),url,digest[7..],item.GetProperty("size").GetInt64()));
            }
        }
        return packages.OrderByDescending(x=>x.Version).DistinctBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal async Task<ModBundle> Download(CancellationToken token)
    {
        if(Size is <1 or >33554432)throw new InvalidDataException("Unexpected package size.");
        var path=Path.GetTempFileName();
        try{
            var data=await Client.GetByteArrayAsync(Url,token);
            if(data.Length!=Size || !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).Equals(Digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Release digest mismatch.");
            await File.WriteAllBytesAsync(path,data,token);
            var p=ModBundle.Read(path);
            if(p.Id!=Id || p.Metadata.Version!=Version || !p.Hash.Equals(Digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package does not match the selected asset.");
            return p;
        }finally{File.Delete(path);}
    }
    internal static async Task<List<ModBundle>> Resolve(IEnumerable<Asset> selected,Asset[] catalog,CancellationToken token)
    {
        var queue=new Queue<Asset>(selected);
        var packages=new List<ModBundle>();
        var installed=ModManager.Rows();
        while(queue.TryDequeue(out var next)){
            if(packages.Any(p=>p.Id.Equals(next.Id,StringComparison.OrdinalIgnoreCase)))continue;
            if(packages.Count>=16 || packages.Sum(p=>(long)p.Image.Length)+next.Size>67108864)throw new InvalidOperationException("Batch too large.");
            var package=await next.Download(token);
            packages.Add(package);
            foreach(var (id,min) in package.Metadata.Requires){
                if(installed.Any(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase) && x.Version>=min))continue;
                queue.Enqueue(catalog.FirstOrDefault(a=>a.Id.Equals(id,StringComparison.OrdinalIgnoreCase) && a.Version>=min)
                    ??throw new InvalidOperationException($"Missing {id} >= {min}. Check the author's dependency source."));
            }
        }
        return packages;
    }
}
