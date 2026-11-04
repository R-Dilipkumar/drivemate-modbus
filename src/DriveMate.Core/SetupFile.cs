using System.Text.Json;

namespace DriveMate.Core;

/// <summary>A device's saved configuration. Control values such as Enable are never included.</summary>
public sealed record DeviceSetup(
    int FormatVersion,
    string DeviceType,
    DateTime SavedAtUtc,
    Dictionary<string, double> Values);

/// <summary>The file couldn't be read or doesn't make sense.</summary>
public sealed class SetupFileException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Saves and loads setups as JSON files.</summary>
public static class SetupFile
{
    /// <summary>Raise this if the file layout ever changes, and teach Load to read the older layout.</summary>
    public const int CurrentFormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public static void Save(string path, DeviceSetup setup)
    {
        // Write to a temporary file, then swap it in, so a crash can't leave a half-written setup.
        string temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(setup, Options));
        File.Move(temporaryPath, path, overwrite: true);
    }

    /// <exception cref="SetupFileException">The file is missing, damaged, or from a newer version.</exception>
    public static DeviceSetup Load(string path)
    {
        DeviceSetup setup;
        try
        {
            setup = JsonSerializer.Deserialize<DeviceSetup>(File.ReadAllText(path), Options)
                ?? throw new SetupFileException($"{Path.GetFileName(path)} is empty.");
        }
        catch (JsonException ex)
        {
            throw new SetupFileException($"{Path.GetFileName(path)} isn't a valid setup file: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SetupFileException($"Couldn't read {Path.GetFileName(path)}: {ex.Message}", ex);
        }

        if (setup.FormatVersion > CurrentFormatVersion)
        {
            throw new SetupFileException(
                $"{Path.GetFileName(path)} uses file format {setup.FormatVersion}, but this version of DriveMate only understands up to {CurrentFormatVersion}.");
        }

        if (setup.FormatVersion < 1)
        {
            throw new SetupFileException($"{Path.GetFileName(path)} has an invalid file format number: {setup.FormatVersion}.");
        }

        return setup;
    }
}
