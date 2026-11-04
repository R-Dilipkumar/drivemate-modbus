using System.Reflection;
using System.Runtime.Loader;
using DriveMate.Contracts;

namespace DriveMate.Core;

public sealed record PluginLoadFailure(string Location, string Reason);

public sealed record PluginLoadResult(IReadOnlyList<IDevicePlugin> Plugins, IReadOnlyList<PluginLoadFailure> Failures);

/// <summary>
/// Finds device plugins at runtime. Each plugin lives in its own folder, with a DLL named after
/// the folder: plugins\MyDevice\MyDevice.dll. Plugins run with the same rights as the app, so
/// only trusted plugins should be installed.
/// </summary>
public static class PluginLoader
{
    public static PluginLoadResult LoadFrom(string pluginsFolder)
    {
        var plugins = new List<IDevicePlugin>();
        var failures = new List<PluginLoadFailure>();

        if (!Directory.Exists(pluginsFolder))
        {
            failures.Add(new PluginLoadFailure(pluginsFolder, "The plugins folder doesn't exist."));
            return new PluginLoadResult(plugins, failures);
        }

        foreach (string folder in Directory.GetDirectories(pluginsFolder).Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                plugins.Add(LoadOne(folder));
            }
            catch (Exception ex)
            {
                // Outside code can fail in many ways. One bad plugin must not stop the others,
                // and the failure must be reported rather than hidden.
                failures.Add(new PluginLoadFailure(folder, DescribeError(ex)));
            }
        }

        return new PluginLoadResult(plugins, failures);
    }

    private static IDevicePlugin LoadOne(string folder)
    {
        string name = Path.GetFileName(folder);
        string dllPath = Path.Combine(folder, name + ".dll");
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException($"Expected a plugin file named {name}.dll in this folder.");
        }

        var context = new PluginLoadContext(dllPath);
        Assembly assembly = context.LoadFromAssemblyName(new AssemblyName(name));

        // Reflection: look inside the DLL for a class that follows the agreement.
        List<Type> pluginTypes = assembly.GetTypes()
            .Where(t => typeof(IDevicePlugin).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })
            .ToList();
        if (pluginTypes.Count != 1)
        {
            throw new InvalidOperationException(
                $"Expected exactly one class implementing IDevicePlugin in {name}.dll, found {pluginTypes.Count}.");
        }

        return (IDevicePlugin)Activator.CreateInstance(pluginTypes[0])!;
    }

    private static string DescribeError(Exception error)
    {
        Exception inner = error is ReflectionTypeLoadException { LoaderExceptions: [{ } first, ..] } ? first : error;
        return $"{inner.GetType().Name}: {inner.Message}";
    }

    /// <summary>A plugin's private space for its DLLs. Anything not found here falls back to the main app.</summary>
    private sealed class PluginLoadContext(string pluginPath)
        : AssemblyLoadContext(Path.GetFileNameWithoutExtension(pluginPath))
    {
        // Reads the plugin's .deps.json file to work out where its dependencies are.
        private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}
