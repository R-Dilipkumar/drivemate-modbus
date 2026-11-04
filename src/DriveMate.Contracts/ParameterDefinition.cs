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

/// <summary>
/// Describes one device value: where it is stored and how to convert it.
/// A device type is mostly a list of these, written as data rather than code.
/// </summary>
/// <param name="Scale">Real value = raw value x Scale. 5.6 A stored as 56 has a Scale of 0.1.</param>
/// <param name="Min">Lowest allowed real value, in <paramref name="Unit"/>.</param>
/// <param name="Max">Highest allowed real value, in <paramref name="Unit"/>.</param>
/// <param name="IsCommand">True for an action such as "reset", which doesn't hold the written value.</param>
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
    bool IsCommand = false)
{
    public bool IsWritable => Area == RegisterArea.Holding;

    public ushort RegisterCount => Type == RegisterType.Int32 ? (ushort)2 : (ushort)1;
}
