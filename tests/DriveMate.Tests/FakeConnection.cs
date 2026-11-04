using DriveMate.Contracts;

namespace DriveMate.Tests;

/// <summary>A stand-in device, used to create failures a well-behaved simulator never would.</summary>
internal sealed class FakeConnection : IDeviceConnection
{
    public Dictionary<ushort, ushort> Registers { get; } = [];
    public List<ushort> WrittenAddresses { get; } = [];
    public bool IgnoresWrites { get; init; }

    /// <summary>Writes start failing once this many have succeeded.</summary>
    public int? FailAfterWrites { get; init; }

    public bool IsConnected => true;

    public Task ConnectAsync(string host, int port, byte unitId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public void Disconnect()
    {
    }

    public Task<ushort[]> ReadRegistersAsync(RegisterArea area, ushort address, ushort count) =>
        Task.FromResult(Enumerable.Range(address, count)
            .Select(a => Registers.GetValueOrDefault((ushort)a))
            .ToArray());

    public Task WriteRegistersAsync(ushort address, ushort[] values)
    {
        if (WrittenAddresses.Count >= FailAfterWrites)
        {
            throw new DeviceCommunicationException($"Simulated failure writing register {address}.");
        }

        WrittenAddresses.Add(address);
        if (!IgnoresWrites)
        {
            Registers[address] = values[0];
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}
