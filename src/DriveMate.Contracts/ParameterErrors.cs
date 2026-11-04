namespace DriveMate.Contracts;

/// <summary>The value was refused here, before anything was sent to the device.</summary>
public sealed class ParameterRejectedException(string message) : Exception(message);

/// <summary>The device accepted a write but then reported a different value.</summary>
public sealed class WriteVerificationException(string message) : Exception(message);
