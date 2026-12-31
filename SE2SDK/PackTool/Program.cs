using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

try
{
    if (args.Length != 2) throw new ArgumentException("Specify the .mod.dll and output directory.");
    var dll = new FileInfo(args[0]);
    var match = Regex.Match(dll.Name, @"\A([A-Za-z][A-Za-z0-9_]{0,63})\.mod\.dll\z");
    var id = match.Groups[1].Value;
    if (!match.Success || Regex.IsMatch(id, @"^(DevConsole|CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$", RegexOptions.IgnoreCase))
        throw new InvalidDataException("Invalid or reserved mod ID.");
    var json = new FileInfo(Path.ChangeExtension(dll.FullName, ".json"));
    if (json.Length > 65536 || dll.Length > 32 * 1024 * 1024)
        throw new InvalidDataException("Manifest or assembly exceeds the package limit.");
    var bytes = File.ReadAllBytes(json.FullName);
    using var doc = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0));
    var root = doc.RootElement;
    var version = root.GetProperty("version").GetString() ?? "";
    if (root.GetProperty("id").GetString() != id || !Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") ||
        !Version.TryParse(version, out _))
        throw new InvalidDataException("Check manifest ID and version.");
    var folder = Directory.CreateDirectory(args[1]);
    string destination = Path.Combine(folder.FullName, $"{id}-{version}.se2mod");
    string temporary = Path.Combine(folder.FullName, Guid.NewGuid().ToString("N") + ".tmp");
    try
    {
        using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(dll.FullName, dll.Name);
            using var stream = zip.CreateEntry(json.Name).Open();
            stream.Write(bytes);
        }
        File.Move(temporary, destination, overwrite: true);
        Console.WriteLine($"Packaged {destination}");
    }
    finally { File.Delete(temporary); }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"SE2Pack: {error.Message}");
    return 1;
}
