namespace DriveMate.Simulator;

/// <summary>
/// A software model of a made-up remote I/O module with four digital inputs, four digital outputs
/// and two analog inputs. It keeps each channel in its own register, and has no coils.
/// The wiring below is invented so that a demo shows something happening.
/// </summary>
public sealed class SimulatedRemoteIo : ISimulatedDevice
{
    public const int OutputCount = 4;

    // Holding register addresses (read and write).
    public const ushort Output1Address = 0; // Outputs 1 to 4 use addresses 0 to 3.
    public const ushort WatchdogTimeAddress = 10;
    public const ushort AnalogFilterAddress = 11;
    public const ushort WatchdogResetAddress = 12;

    // Input register addresses (read only).
    public const ushort StatusAddress = 0;
    public const ushort Input1Address = 1; // Inputs 1 to 4 use addresses 1 to 4.
    public const ushort Analog1Address = 5;
    public const ushort Analog2Address = 6;

    public const ushort StatusOk = 0;
    public const ushort StatusWatchdogTripped = 1;

    private const double Analog2TimeConstantSec = 3;
    private const double Analog2OnVolts = 10;
    private const double AnalogMaxVolts = 10;
    private const double SwitchPointVolts = 5;

    private readonly object _lock = new();
    private readonly ushort[] _outputs = new ushort[OutputCount];

    private ushort _watchdogTimeMs = 2000;
    private ushort _analogFilterMs;

    private double _timeSec;
    private double _secSinceLastRequest;
    private bool _heardFromController;
    private bool _watchdogTripped;
    private bool _input3;
    private double _analog1Volts;
    private double _analog2Volts;

    public void Step(double elapsedSec)
    {
        if (elapsedSec <= 0)
        {
            return;
        }

        lock (_lock)
        {
            _timeSec += elapsedSec;
            CheckWatchdog(elapsedSec);

            // Analog 1 is a slow wave with fast ripple on top, which the filter setting can smooth.
            double wave = 5 + (3 * Math.Sin(2 * Math.PI * _timeSec / 10));
            double ripple = 0.5 * Math.Sin(2 * Math.PI * _timeSec * 7);
            double raw = Math.Clamp(wave + ripple, 0, AnalogMaxVolts);
            double filterSec = _analogFilterMs / 1000.0;
            _analog1Volts = filterSec <= 0
                ? raw
                : _analog1Volts + ((raw - _analog1Volts) * Math.Min(1, elapsedSec / filterSec));

            // Analog 2 acts like something that warms up slowly while Output 2 is on.
            double target = _outputs[1] == 1 ? Analog2OnVolts : 0;
            _analog2Volts += (target - _analog2Volts) * Math.Min(1, elapsedSec / Analog2TimeConstantSec);
        }
    }

    /// <summary>Flips Input 3, standing in for a person pressing a real switch.</summary>
    public bool FlipInput3()
    {
        lock (_lock)
        {
            _input3 = !_input3;
            return _input3;
        }
    }

    public RegisterError TryReadHolding(ushort start, ushort count, out ushort[] values)
    {
        lock (_lock)
        {
            NoteRequest();
            values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                int address = start + i;
                switch (address)
                {
                    case >= Output1Address and < Output1Address + OutputCount:
                        values[i] = _outputs[address - Output1Address];
                        break;
                    case WatchdogTimeAddress: values[i] = _watchdogTimeMs; break;
                    case AnalogFilterAddress: values[i] = _analogFilterMs; break;
                    case WatchdogResetAddress: values[i] = 0; break;
                    default: return RegisterError.NoSuchRegister;
                }
            }

            return RegisterError.None;
        }
    }

    /// <summary>Checks every value first, so a refused request changes nothing at all.</summary>
    public RegisterError TryWriteHolding(ushort start, ushort[] values)
    {
        lock (_lock)
        {
            NoteRequest();
            for (int i = 0; i < values.Length; i++)
            {
                RegisterError error = CheckWrite(start + i, values[i]);
                if (error != RegisterError.None)
                {
                    return error;
                }
            }

            for (int i = 0; i < values.Length; i++)
            {
                ApplyWrite(start + i, values[i]);
            }

            return RegisterError.None;
        }
    }

    public RegisterError TryReadInput(ushort start, ushort count, out ushort[] values)
    {
        lock (_lock)
        {
            NoteRequest();
            values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                switch (start + i)
                {
                    case StatusAddress:
                        values[i] = _watchdogTripped ? StatusWatchdogTripped : StatusOk;
                        break;
                    case Input1Address: // Blinks once a second, like a pulse from a sensor.
                        values[i] = (int)(_timeSec * 2) % 2 == 0 ? (ushort)1 : (ushort)0;
                        break;
                    case Input1Address + 1: // Wired back from Output 1.
                        values[i] = _outputs[0];
                        break;
                    case Input1Address + 2:
                        values[i] = _input3 ? (ushort)1 : (ushort)0;
                        break;
                    case Input1Address + 3: // Switches on once Analog 2 passes the halfway point.
                        values[i] = _analog2Volts > SwitchPointVolts ? (ushort)1 : (ushort)0;
                        break;
                    case Analog1Address: values[i] = (ushort)Math.Round(_analog1Volts * 100); break;
                    case Analog2Address: values[i] = (ushort)Math.Round(_analog2Volts * 100); break;
                    default: return RegisterError.NoSuchRegister;
                }
            }

            return RegisterError.None;
        }
    }

    private void NoteRequest()
    {
        _heardFromController = true;
        _secSinceLastRequest = 0;
    }

    /// <summary>
    /// The safety idea behind a watchdog: if the controller goes silent, nothing can send
    /// "turn off" any more, so the module switches its own outputs off.
    /// </summary>
    private void CheckWatchdog(double elapsedSec)
    {
        if (!_heardFromController || _watchdogTimeMs == 0 || _watchdogTripped)
        {
            return;
        }

        _secSinceLastRequest += elapsedSec;
        if (_secSinceLastRequest * 1000 > _watchdogTimeMs)
        {
            _watchdogTripped = true;
            Array.Clear(_outputs);
        }
    }

    private static RegisterError CheckWrite(int address, ushort value)
    {
        bool allowed;
        switch (address)
        {
            case >= Output1Address and < Output1Address + OutputCount:
            case WatchdogResetAddress:
                allowed = value <= 1;
                break;
            case WatchdogTimeAddress:
                allowed = value <= 60000;
                break;
            case AnalogFilterAddress:
                allowed = value <= 5000;
                break;
            default:
                return RegisterError.NoSuchRegister;
        }

        return allowed ? RegisterError.None : RegisterError.ValueNotAllowed;
    }

    private void ApplyWrite(int address, ushort value)
    {
        switch (address)
        {
            case >= Output1Address and < Output1Address + OutputCount:
                // Outputs stay off until the watchdog is reset, so nothing switches on by surprise.
                _outputs[address - Output1Address] = _watchdogTripped ? (ushort)0 : value;
                break;
            case WatchdogTimeAddress: _watchdogTimeMs = value; break;
            case AnalogFilterAddress: _analogFilterMs = value; break;
            case WatchdogResetAddress:
                if (value == 1)
                {
                    _watchdogTripped = false;
                }

                break;
        }
    }
}
