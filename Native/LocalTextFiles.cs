using System.Text.Json;

namespace SE2ML.Native;

internal static partial class LocalTextReader
{
    private static string Normalize(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)) return "en-US";
        var parts=name.Replace('_','-').Split('-');
        if(parts.Length>2 || parts.Any(s=>s.Length!=2 || !s.All(char.IsAsciiLetter))) return "en-US";
        string language=parts[0].ToLowerInvariant();
        if(language=="cs") language="cz";
        if(parts.Length==2) return language+"-"+parts[1].ToUpperInvariant();
        return language+"-"+(language switch { "en"=>"US", "pt"=>"BR", "zh"=>"CN", "uk"=>"UA", _=>language.ToUpperInvariant() });
    }

    internal static LocalizedTexts ReadFiles(string root,string? requested,Action<string>? log=null)
    {
        var culture=Normalize(requested);
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        void Add(string locale)
        {
            var folder=Path.Combine(root,locale);
            if(!Directory.Exists(folder)) return;
            foreach(var file in Directory.EnumerateFiles(folder,"*.loc-texts").Order(StringComparer.Ordinal))
            {
                try
                {
                    if(new FileInfo(file).Length>4_000_000) continue;
                    using var stream=File.OpenRead(file);
                    using var json=JsonDocument.Parse(stream,new JsonDocumentOptions
                        { AllowTrailingCommas=true, CommentHandling=JsonCommentHandling.Skip, MaxDepth=16 });
                    if(json.RootElement.ValueKind!=JsonValueKind.Object) continue;
                    foreach(var pair in json.RootElement.EnumerateObject())
                        if(pair.Value.ValueKind==JsonValueKind.String) values[pair.Name]=pair.Value.GetString()!;
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
                { log?.Invoke($"Skipped localization file {Path.GetFileName(file)}: {ex.Message}"); }
            }
        }
        Add("en-US");
        if(culture!="en-US") Add(culture);
        return new(culture,values);
    }
}
