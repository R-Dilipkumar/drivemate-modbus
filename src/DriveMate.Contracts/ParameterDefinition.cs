namespace DriveMate.Contracts;

/// <summary>Which Modbus table a value lives in.</summary>
public enum RegisterArea
{
    /// <summary>Read and write. Used for settings.</summary>
    Holding,

    /// <summary>Read only. Used for live values.</summary>
    Input,
}

/// <summary>How the raw 16-bit registers should be read as a number.</summary>
public enum RegisterType
{
    UInt16,
    Int16,

    /// <summary>Two registers, with the high half first.</summary>
    Int32,
}

/// <summary>What kind of thing a writable value is. This decides whether a saved setup includes it.</summary>
public enum SettingKind
{
    /// <summary>How the device is set up, such as a current limit. Saved in setups.</summary>
    Configuration,

    /// <summary>How the device is being run right now, such as Enable. Never saved, so a setup can't start a motor.</summary>
    Control,

    /// <summary>A one-off action, such as "reset". It doesn't hold the written value, and it is never saved.</summary>
    Command,
}

/// <summary>
/// Describes one device value: where it is stored and how to convert it.
/// A device type is mostly a list of these, written as data rather than code.
/// </summary>
/// <param name="Scale">Real value = raw value x Scale. 5.6 A stored as 56 has a Scale of 0.1.</param>
/// <param name="Min">Lowest allowed real value, in <paramref name="Unit"/>.</param>
/// <param name="Max">Highest allowed real value, in <paramref name="Unit"/>.</param>
/// <param name="ValueLabels">Words to show for code values, such as 4 = "F004 Overcurrent".</param>
/// <param name="IsFaultIndicator">
/// Marks the one live value that shows a device's fault: 0 means no fault, and anything else is a
/// fault code. This lets the main app keep a fault log without knowing anything about the device.
/// </param>
public sealed record ParameterDefinition(
    string Id,
    string Name,
    RegisterArea Area,
    ushort Address,
    RegisterType Type,
    double Scale,
    string Unit,
    double Min,
    double Max,
    string Description,
    SettingKind Kind = SettingKind.Configuration,
    IReadOnlyDictionary<int, string>? ValueLabels = null,
    bool IsFaultIndicator = false)
{
    public bool IsWritable => Area == RegisterArea.Holding;

    public ushort RegisterCount => Type == RegisterType.Int32 ? (ushort)2 : (ushort)1;

    public bool IsCommand => Kind == SettingKind.Command;

    public bool IsSavedInSetup => IsWritable && Kind == SettingKind.Configuration;

    /// <summary>Codes such as a fault number can't be drawn as a meaningful line.</summary>
    public bool CanBeGraphed => ValueLabels is null;
}
