using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NModbus;

namespace DriveMate.Simulator;

/// <summary>
/// Makes a <see cref="SimulatedServo"/> reachable over real Modbus TCP.
/// It listens on this PC only, because Modbus has no login or security of its own.
/// </summary>
public sealed class SimulatorServer : IAsyncDisposable
{
    private const int ClockTickMs = 20;

    private readonly TcpListener _listener;
    private readonly IModbusSlaveNetwork _network;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listenTask;
    private readonly Task _clockTask;
    private bool _disposed;

    /// <param name="port">Port to listen on. 0 lets Windows pick a free one, which tests use.</param>
    /// <param name="runClock">False leaves time to the caller, so tests get repeatable results.</param>
    public SimulatorServer(SimulatedServo servo, int port = 0, byte unitId = 1, bool runClock = true)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        var factory = new ModbusFactory();
        _network = factory.CreateSlaveNetwork(_listener);
        _network.AddSlave(factory.CreateSlave(unitId, new ServoDataStore(servo)));

        _listenTask = _network.ListenAsync(_stop.Token);
        _clockTask = runClock ? RunClockAsync(servo, _stop.Token) : Task.CompletedTask;
    }

    public int Port { get; }

    private static async Task RunClockAsync(SimulatedServo servo, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(ClockTickMs));
        long lastTick = Stopwatch.GetTimestamp();
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                servo.Step(Stopwatch.GetElapsedTime(lastTick).TotalSeconds);
                lastTick = Stopwatch.GetTimestamp();
            }
        }
        catch (OperationCanceledException)
        {
            // This is the normal way the clock stops.
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Stopping twice must be harmless, which is the rule for anything disposable in .NET.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stop.CancelAsync();
        _listener.Stop();
        await _clockTask;

        try
        {
            await _listenTask;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
        {
            // Stopping the listener interrupts its waiting accept call. That is expected here.
        }

        if (_network is IDisposable disposable)
        {
            disposable.Dispose();
        }

        _stop.Dispose();
    }
}
