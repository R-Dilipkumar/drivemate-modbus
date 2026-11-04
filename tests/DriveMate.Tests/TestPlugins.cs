using DriveMate.Contracts;
using DriveMate.Core;

namespace DriveMate.Tests;

/// <summary>
/// Loads the real plugins once, the same way the app does. Loading the same plugin twice in one
/// process isn't something the app ever does, and WPF can't tell the two copies apart.
/// </summary>
internal static class TestPlugins
{
    private const string ServoTypeId = "sample.servo.sd100";

    private static readonly Lazy<PluginLoadResult> Loaded = new(() => PluginLoader.LoadFrom(FindPluginsFolder()));

    public static PluginLoadResult All => Loaded.Value;

    public static IDevicePlugin Servo => All.Plugins.Single(p => p.DeviceTypeId == ServoTypeId);

    public static ParameterDefinition ServoSetting(string id) => Servo.Settings.Single(p => p.Id == id);

    public static ParameterDefinition ServoLiveValue(string id) => Servo.LiveValues.Single(p => p.Id == id);

    /// <summary>Plugins build into the app's output folder, under the same configuration as these tests.</summary>
    private static string FindPluginsFolder()
    {
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string targetFramework = testOutput.Name;
        string configuration = testOutput.Parent!.Name;

        DirectoryInfo? root = testOutput;
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DriveMate.slnx")))
        {
            root = root.Parent;
        }

        if (root is null)
        {
            throw new DirectoryNotFoundException($"Couldn't find the repo root above {testOutput.FullName}.");
        }

        return Path.Combine(root.FullName, "src", "DriveMate.App", "bin", configuration, targetFramework, "plugins");
    }
}
