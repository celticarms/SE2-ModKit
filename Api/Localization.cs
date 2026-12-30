using System.Collections.Frozen;

namespace SE2ML;

/// <summary>Resolved UI strings from the local SE2 installation. English is the fallback locale.</summary>
public sealed class LocalizedTexts
{
    public static LocalizedTexts Empty { get; }=new("en-US",new());
    public string Culture { get; }
    public FrozenDictionary<string,string> Values { get; }
    internal LocalizedTexts(string culture,Dictionary<string,string> values)
    {
        Culture=culture;
        Values=values.ToFrozenDictionary(StringComparer.Ordinal);
    }
    public string Get(string key,string? fallback=null) => Values.GetValueOrDefault(key) ?? fallback ?? key;

    /// <summary>Resolve a mod's own translations in order of exact culture, language, English and fallback.</summary>
    public string Select(IReadOnlyDictionary<string,string> translations,string fallback)
    {
        var parts=Culture.Split('-');
        return translations.GetValueOrDefault(Culture) ?? translations.GetValueOrDefault(parts[0]) ??
            translations.GetValueOrDefault("en-US") ?? translations.GetValueOrDefault("en") ?? fallback;
    }
}

public sealed partial record SessionInfo
{
    public LocalizedTexts Texts { get; init; }=LocalizedTexts.Empty;
}

public sealed partial class ModContext
{
    public LocalizedTexts Texts => Session?.Texts ?? LocalizedTexts.Empty;
}
