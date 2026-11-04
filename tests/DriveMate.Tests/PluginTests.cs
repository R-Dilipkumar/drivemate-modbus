using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using DriveMate.Contracts;
using DriveMate.Core;

namespace DriveMate.Tests;

public class PluginTests
{
    private sealed class FakeSession : IDeviceSession
    {
        public event EventHandler<DeviceSnapshot>? SnapshotChanged;

        public List<(string Id, double Value)> Writes { get; } = [];

        public void Publish(DeviceSnapshot snapshot) => SnapshotChanged?.Invoke(this, snapshot);

        public Task<double> WriteAsync(ParameterDefinition parameter, double value)
        {
            Writes.Add((parameter.Id, value));
            return Task.FromResult(value);
        }
    }

    private static ToggleButton FindSwitch(DependencyObject parent, string content)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is ToggleButton button && Equals(button.Content, content))
            {
                return button;
            }

            if (child is DependencyObject node && FindSwitchOrNull(node, content) is { } found)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"No switch named {content}.");
    }

    private static ToggleButton? FindSwitchOrNull(DependencyObject parent, string content)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is ToggleButton button && Equals(button.Content, content))
            {
                return button;
            }

            if (child is DependencyObject node && FindSwitchOrNull(node, content) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    [Fact]
    public void Remote_io_switch_writes_only_when_a_person_changes_it()
    {
        IDevicePlugin plugin = TestPlugins.RemoteIo;

        RunOnScreenThread(() =>
        {
            var session = new FakeSession();
            var screen = (FrameworkElement)plugin.CreateScreen(session);

            // A value arriving from the device moves the switch, and must not be written back.
            session.Publish(SnapshotWithAllValues(plugin, 0));
            Dictionary<string, double> values = plugin.Settings.Concat(plugin.LiveValues).ToDictionary(p => p.Id, _ => 0.0);
            values["output_1"] = 1;
            session.Publish(new DeviceSnapshot(true, values));
            ToggleButton output1 = FindSwitch(screen, "Output 1");
            Assert.True(output1.IsChecked);
            Assert.Empty(session.Writes);

            // This is how accessibility tools press it, and it raises no Click event.
            ((IToggleProvider)new ToggleButtonAutomationPeer(FindSwitch(screen, "Output 2"))).Toggle();
            Assert.Equal([("output_2", 1.0)], session.Writes);

            ((IToggleProvider)new ToggleButtonAutomationPeer(FindSwitch(screen, "Output 2"))).Toggle();
            Assert.Equal([("output_2", 1.0), ("output_2", 0.0)], session.Writes);

            // Losing the connection resets the switches, also without writing anything.
            session.Writes.Clear();
            session.Publish(new DeviceSnapshot(false, new Dictionary<string, double>()));
            Assert.False(output1.IsChecked);
            Assert.Empty(session.Writes);
        });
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
    public void Both_device_types_load_as_separate_plugins()
    {
        Assert.Equal(
            ["sample.servo.sd100", "sample.io.sr8"],
            TestPlugins.All.Plugins.Select(p => p.DeviceTypeId));
    }

    [Fact]
    public void Device_type_ids_are_unique()
    {
        List<string> ids = TestPlugins.All.Plugins.Select(p => p.DeviceTypeId).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Each_plugin_uses_each_parameter_id_only_once()
    {
        foreach (IDevicePlugin plugin in TestPlugins.All.Plugins)
        {
            List<string> ids = plugin.Settings.Concat(plugin.LiveValues).Select(p => p.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }
    }

    [Fact]
    public void Main_app_has_no_reference_to_any_plugin()
    {
        // These are the libraries the main app and its supporting code were built against.
        Assembly[] mainParts =
        [
            typeof(DriveMate.App.ViewModels.MainViewModel).Assembly,
            typeof(PluginLoader).Assembly,
            typeof(DriveMate.Connection.ParameterService).Assembly,
            typeof(IDevicePlugin).Assembly,
            typeof(DriveMate.Data.IHistoryStore).Assembly,
            typeof(DriveMate.Api.LocalApiServer).Assembly,
        ];

        foreach (Assembly part in mainParts)
        {
            Assert.DoesNotContain(part.GetReferencedAssemblies(), a => a.Name!.Contains("Plugins"));
        }
    }

    [Theory]
    [InlineData("DriveMate.App")]
    [InlineData("DriveMate.Core")]
    [InlineData("DriveMate.Connection")]
    [InlineData("DriveMate.Contracts")]
    [InlineData("DriveMate.Data")]
    [InlineData("DriveMate.Api")]
    [InlineData("DriveMate.Assistant")]
    [InlineData("DriveMate.Assistant.Llm")]
    public void Main_app_source_never_mentions_a_device_type(string project)
    {
        string folder = Path.Combine(TestPlugins.RepoRoot, "src", project);
        string[] deviceWords = ["servo", "SD-100", "SR-8", "remote i/o", "RemoteIo"];

        List<string> mentions = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".cs" or ".xaml" or ".csproj")
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => deviceWords.Any(word => File.ReadAllText(f).Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.Empty(mentions);
    }

    [Fact]
    public void Remote_io_setup_is_always_safe_and_never_holds_an_output()
    {
        Assert.Null(TestPlugins.RemoteIo.WhyNotSafeToApplySetup(new Dictionary<string, double>()));
        Assert.Equal(
            ["watchdog_time", "analog_filter"],
            TestPlugins.RemoteIo.Settings.Where(p => p.IsSavedInSetup).Select(p => p.Id));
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
