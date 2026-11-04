using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Core;

namespace DriveMate.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("drivemate-setups-").FullName;

    private string PathFor(string name) => Path.Combine(_folder, name);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static IDevicePlugin Servo => TestPlugins.Servo;

    private static DeviceSetup ValidServoSetup() => new(
        SetupFile.CurrentFormatVersion,
        Servo.DeviceTypeId,
        new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc),
        new Dictionary<string, double>
        {
            ["max_speed"] = 2500,
            ["accel_time"] = 800,
            ["decel_time"] = 900,
            ["current_limit"] = 7.5,
        });

    [Fact]
    public void File_round_trip_keeps_every_value()
    {
        string path = PathFor("setup.json");
        DeviceSetup original = ValidServoSetup();

        SetupFile.Save(path, original);
        DeviceSetup loaded = SetupFile.Load(path);

        Assert.Equal(original.DeviceType, loaded.DeviceType);
        Assert.Equal(original.SavedAtUtc, loaded.SavedAtUtc);
        Assert.Equal(original.Values, loaded.Values);
    }

    [Fact]
    public void Saving_leaves_no_temporary_file_behind()
    {
        string path = PathFor("setup.json");

        SetupFile.Save(path, ValidServoSetup());
        SetupFile.Save(path, ValidServoSetup()); // Overwriting works too.

        Assert.Equal(["setup.json"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("""{ "formatVersion": 1, "deviceType": "x", "savedAtUtc": "2026-11-04T00:00:00Z" }""")]
    [InlineData("""{ "formatVersion": 1, "deviceType": null, "savedAtUtc": "2026-11-04T00:00:00Z", "values": {} }""")]
    [InlineData("""{ "formatVersion": 0, "deviceType": "x", "savedAtUtc": "2026-11-04T00:00:00Z", "values": {} }""")]
    public void Damaged_file_gives_a_clear_error(string content)
    {
        string path = PathFor("bad.json");
        File.WriteAllText(path, content);

        var error = Assert.Throws<SetupFileException>(() => SetupFile.Load(path));

        Assert.Contains("bad.json", error.Message);
    }

    [Fact]
    public void File_from_a_newer_version_is_refused_rather_than_guessed_at()
    {
        string path = PathFor("future.json");
        File.WriteAllText(path, """{ "formatVersion": 99, "deviceType": "x", "savedAtUtc": "2026-11-04T00:00:00Z", "values": {} }""");

        var error = Assert.Throws<SetupFileException>(() => SetupFile.Load(path));

        Assert.Contains("99", error.Message);
    }

    [Fact]
    public void Missing_file_gives_a_clear_error()
    {
        Assert.Throws<SetupFileException>(() => SetupFile.Load(PathFor("nothing-here.json")));
    }

    [Fact]
    public void Valid_setup_fits()
    {
        SetupService.CheckFits(Servo, ValidServoSetup());
    }

    [Fact]
    public void Setup_for_another_device_type_is_refused()
    {
        DeviceSetup setup = ValidServoSetup() with { DeviceType = "another.device" };

        var error = Assert.Throws<SetupRejectedException>(() => SetupService.CheckFits(Servo, setup));

        Assert.Contains("another.device", error.Message);
    }

    [Theory]
    [InlineData("enable")] // A hand-edited file must not be able to start the motor.
    [InlineData("target_speed")]
    [InlineData("not_a_real_setting")]
    public void Setup_with_a_value_that_is_not_saved_configuration_is_refused(string id)
    {
        DeviceSetup setup = ValidServoSetup();
        setup.Values[id] = 1;

        var error = Assert.Throws<SetupRejectedException>(() => SetupService.CheckFits(Servo, setup));

        Assert.Contains(id, error.Message);
    }

    [Fact]
    public void Setup_missing_a_value_is_refused()
    {
        DeviceSetup setup = ValidServoSetup();
        setup.Values.Remove("current_limit");

        var error = Assert.Throws<SetupRejectedException>(() => SetupService.CheckFits(Servo, setup));

        Assert.Contains("current_limit", error.Message);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(5.55)]
    public void Hand_edited_value_gets_the_same_checks_as_a_typed_one(double currentLimit)
    {
        DeviceSetup setup = ValidServoSetup();
        setup.Values["current_limit"] = currentLimit;

        Assert.Throws<SetupRejectedException>(() => SetupService.CheckFits(Servo, setup));
    }

    [Fact]
    public async Task Only_settings_that_differ_are_listed_as_changes()
    {
        var device = new FakeConnection();
        var service = new SetupService(new ParameterService(device));
        device.Registers[110] = 2500; // Maximum speed already matches.
        device.Registers[111] = 500;
        device.Registers[112] = 900; // Deceleration time already matches.
        device.Registers[113] = 100;

        IReadOnlyList<SetupChange> changes = await service.FindChangesAsync(Servo, ValidServoSetup());

        Assert.Equal(["accel_time", "current_limit"], changes.Select(c => c.Parameter.Id));
        Assert.Equal(10, changes.Single(c => c.Parameter.Id == "current_limit").CurrentValue);
        Assert.Equal(7.5, changes.Single(c => c.Parameter.Id == "current_limit").NewValue);
    }

    [Fact]
    public async Task Failure_partway_says_exactly_how_far_it_got()
    {
        var device = new FakeConnection { FailAfterWrites = 1 };
        var service = new SetupService(new ParameterService(device));
        IReadOnlyList<SetupChange> changes = await service.FindChangesAsync(Servo, ValidServoSetup());

        var error = await Assert.ThrowsAsync<SetupApplyException>(() => service.ApplyAsync(changes));

        Assert.Contains("1 of 4", error.Message);
        Assert.Contains("Acceleration time", error.Message);
        Assert.Single(device.WrittenAddresses);
        Assert.Equal("max_speed", Assert.Single(error.AppliedChanges).Parameter.Id);
    }
}
