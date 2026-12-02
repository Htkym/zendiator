using System.Runtime.Loader;

var sdkHost = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var file = Path.Combine(sdkHost, name.Name + ".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};
return await FixProbe.RunAsync(args[1], args[2], args[3], args[4], args[5]);
