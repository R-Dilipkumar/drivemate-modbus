using System.Windows;
using DriveMate.Contracts;
using DriveMate.Core;

namespace DriveMate.Tests;

public class PluginTests
{
    private sealed class FakeSession : IDeviceSession
    {
        public event EventHandler<DeviceSnapshot>? SnapshotChanged;

        public void Publish(DeviceSnapshot snapshot) => SnapshotChanged?.Invoke(this, snapshot);

        public Task<double> WriteAsync(ParameterDefinition parameter, double value) => Task.FromResult(value);
    }

    /// <summary>WPF screens may only be created on a thread set up for them (called STA).</summary>
    private static void RunOnScreenThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException($"A plugin screen failed: {failure}");
        }
    }

    private static DeviceSnapshot SnapshotWithAllValues(IDevicePlugin plugin, double value) =>
        new(true, plugin.Settings.Concat(plugin.LiveValues).ToDictionary(p => p.Id, _ => value));

    [Fact]
    public void Servo_plugin_loads_with_no_failures()
    {
        Assert.Empty(TestPlugins.All.Failures);
        Assert.Contains(TestPlugins.All.Plugins, p => p.DeviceTypeId == "sample.servo.sd100");
    }

    [Fact]
    public void All_plugin_screens_open_twice_after_every_plugin_has_loaded()
    {
        // This is the order that exposed the WPF bug: load everything first, open screens later, then reopen.
        IReadOnlyList<IDevicePlugin> plugins = TestPlugins.All.Plugins;

        RunOnScreenThread(() =>
        {
            foreach (IDevicePlugin plugin in plugins.Reverse().Concat(plugins))
            {
                var session = new FakeSession();
                var screen = Assert.IsAssignableFrom<FrameworkElement>(plugin.CreateScreen(session));

                session.Publish(SnapshotWithAllValues(plugin, 0));
                session.Publish(new DeviceSnapshot(false, new Dictionary<string, double>()));

                screen.Measure(new Size(800, 600));
                screen.Arrange(new Rect(0, 0, 800, 600));
                Assert.True(screen.ActualWidth > 0);
            }
        });
    }

    [Fact]
    public void Plugin_screens_survive_a_value_they_do_not_recognise()
    {
        IReadOnlyList<IDevicePlugin> plugins = TestPlugins.All.Plugins;

        RunOnScreenThread(() =>
        {
            foreach (IDevicePlugin plugin in plugins)
            {
                var session = new FakeSession();
                plugin.CreateScreen(session);
                session.Publish(SnapshotWithAllValues(plugin, 99));
            }
        });
    }

    [Fact]
    public void Servo_refuses_a_setup_while_running()
    {
        var running = new Dictionary<string, double> { ["status"] = 1 };
        var disabled = new Dictionary<string, double> { ["status"] = 0 };
        var faulted = new Dictionary<string, double> { ["status"] = 2 };

        Assert.NotNull(TestPlugins.Servo.WhyNotSafeToApplySetup(running));
        Assert.Null(TestPlugins.Servo.WhyNotSafeToApplySetup(disabled));
        Assert.Null(TestPlugins.Servo.WhyNotSafeToApplySetup(faulted));
    }

    [Fact]
    public void Control_values_and_commands_are_never_saved_in_a_setup()
    {
        List<string> saved = TestPlugins.Servo.Settings.Where(p => p.IsSavedInSetup).Select(p => p.Id).ToList();

        Assert.DoesNotContain("enable", saved);
        Assert.DoesNotContain("target_speed", saved);
        Assert.DoesNotContain("fault_reset", saved);
        Assert.Contains("current_limit", saved);
    }

    [Fact]
    public void Missing_plugins_folder_is_reported_without_crashing()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"drivemate-none-{Guid.NewGuid():N}");

        PluginLoadResult result = PluginLoader.LoadFrom(missing);

        Assert.Empty(result.Plugins);
        Assert.Single(result.Failures);
    }

    [Fact]
    public void Broken_plugins_are_reported_one_by_one_without_crashing()
    {
        string root = Directory.CreateTempSubdirectory("drivemate-plugins-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "EmptyFolder"));
            string damaged = Directory.CreateDirectory(Path.Combine(root, "NotReallyADll")).FullName;
            File.WriteAllText(Path.Combine(damaged, "NotReallyADll.dll"), "This isn't a real DLL.");

            PluginLoadResult result = PluginLoader.LoadFrom(root);

            Assert.Empty(result.Plugins);
            Assert.Equal(2, result.Failures.Count);
            Assert.Contains("EmptyFolder.dll", result.Failures.Single(f => f.Location.EndsWith("EmptyFolder")).Reason);
            Assert.Contains("BadImageFormatException", result.Failures.Single(f => f.Location.EndsWith("NotReallyADll")).Reason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
