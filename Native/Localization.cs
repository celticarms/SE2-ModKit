using Keen.VRage.Library.Localization;

namespace SE2ML.Native;

internal static partial class LocalTextReader
{
    internal static string ContentRoot => Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(typeof(LocalizationManager).Assembly.Location) ?? AppContext.BaseDirectory,
        "..","GameData","Vanilla","Content"));
    private static string Root => Path.Combine(ContentRoot,"MainMenuData","Texts");

    internal static LocalizedTexts Read(LocalizedTexts previous,string? preferred)
    {
        try
        {
            string? actual=LocalizationManager.Instance?.CurrentCulture.String;
            if(!string.IsNullOrWhiteSpace(actual)) preferred=actual;
        }
        catch(Exception) { /* The localization service may be starting. */ }
        try
        {
            string culture=Normalize(preferred);
            if(previous!=LocalizedTexts.Empty && previous.Culture.Equals(culture,StringComparison.OrdinalIgnoreCase)) return previous;
            return ReadFiles(Root,culture,LoaderRuntime.Log);
        }
        catch(Exception ex)
        {
            LoaderRuntime.Log($"SE2 texts unavailable: {ex.Message}");
            return previous;
        }
    }
}

public sealed partial class ClientObserver
{
    private long nextTextCheck;
    private SessionInfo WithTexts(SessionInfo info)
    {
        if(Environment.TickCount64<nextTextCheck) return info;
        nextTextCheck=Environment.TickCount64+2000;
        var texts=LocalTextReader.Read(info.Texts,info.Configuration.Culture);
        return ReferenceEquals(texts,info.Texts) ? info : info with { Texts=texts };
    }
}
