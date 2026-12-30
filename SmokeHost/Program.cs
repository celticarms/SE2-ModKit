using System.Runtime.Loader;

Console.WriteLine("Host reached Main");
foreach (var path in args)
    AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
