namespace DriveMate.Simulator;

/// <summary>Why a register request was refused. The server turns this into a Modbus error.</summary>
public enum RegisterError
{
    None,
    NoSuchRegister,
    ValueNotAllowed,
}

/// <summary>
/// A software model of a made-up servo drive. It knows nothing about networks, so tests can
/// move time forward by hand. The numbers are chosen to behave sensibly, not to match real hardware.
/// </summary>
public sealed class SimulatedServo
{
    // Holding register addresses (read and write).
    public const ushort EnableAddress = 100;
    public const ushort TargetSpeedAddress = 101;
    public const ushort FaultResetAddress = 102;
    public const ushort MaxSpeedAddress = 110;
    public const ushort AccelTimeAddress = 111;
    public const ushort DecelTimeAddress = 112;
    public const ushort CurrentLimitAddress = 113;

    // Input register addresses (read only).
    public const ushort StatusAddress = 0;
    public const ushort ActualSpeedAddress = 1;
    public const ushort MotorCurrentAddress = 2;
    public const ushort DriveTemperatureAddress = 3;
    public const ushort ActiveFaultAddress = 4;
    public const ushort PositionHighAddress = 5;
    public const ushort PositionLowAddress = 6;

    public const ushort StatusDisabled = 0;
    public const ushort StatusRunning = 1;
    public const ushort StatusFault = 2;

    public const ushort FaultOverheating = 2;
    public const ushort FaultOvercurrent = 4;

    private const double RatedSpeedRpm = 3000;
    private const double AmbientTemperatureC = 25;
    private const double OverheatingLimitC = 85;
    private const double IdleCurrentA = 1;
    private const double CurrentAtRatedSpeedA = 1;
    private const double CurrentPerAccelerationA = 0.001; // Amps for each rpm/s of acceleration.
    private const double HeatingPerAmpSquaredC = 0.5;
    private const double ThermalTimeConstantSec = 120;
    private const double CountsPerTurn = 10_000;

    private readonly object _lock = new();

    private ushort _enable;
    private short _targetSpeedRpm;
    private ushort _maxSpeedRpm = 3000;
    private ushort _accelTimeMs = 500;
    private ushort _decelTimeMs = 500;
    private ushort _currentLimitDeciAmps = 100; // 10.0 A

    private double _speedRpm;
    private double _currentA;
    private double _temperatureC;
    private double _positionCounts;
    private ushort _activeFault;

    /// <param name="startTemperatureC">Lets a test begin with a hot drive instead of waiting for it to heat up.</param>
    public SimulatedServo(double startTemperatureC = AmbientTemperatureC)
    {
        _temperatureC = startTemperatureC;
    }

    /// <summary>Moves the model forward in time by <paramref name="elapsedSec"/> seconds.</summary>
    public void Step(double elapsedSec)
    {
        if (elapsedSec <= 0)
        {
            return;
        }

        lock (_lock)
        {
            bool running = _enable == 1 && _activeFault == 0;
            double desiredRpm = running ? Math.Clamp(_targetSpeedRpm, -(double)_maxSpeedRpm, _maxSpeedRpm) : 0;

            // Speed changes gradually. Accel and decel times are each measured across the full speed range.
            bool speedingUp = Math.Abs(desiredRpm) > Math.Abs(_speedRpm);
            double rampTimeSec = (speedingUp ? _accelTimeMs : _decelTimeMs) / 1000.0;
            double rampRateRpmPerSec = RatedSpeedRpm / rampTimeSec;
            double maxChangeRpm = rampRateRpmPerSec * elapsedSec;
            double changeRpm = Math.Clamp(desiredRpm - _speedRpm, -maxChangeRpm, maxChangeRpm);
            _speedRpm += changeRpm;

            double accelerationRpmPerSec = Math.Abs(changeRpm) / elapsedSec;
            _currentA = running
                ? IdleCurrentA
                    + (Math.Abs(_speedRpm) / RatedSpeedRpm * CurrentAtRatedSpeedA)
                    + (accelerationRpmPerSec * CurrentPerAccelerationA)
                : 0;

            // Temperature drifts toward a level set by how much current flows.
            double settledTemperatureC = AmbientTemperatureC + (_currentA * _currentA * HeatingPerAmpSquaredC);
            _temperatureC += (settledTemperatureC - _temperatureC) * Math.Min(1, elapsedSec / ThermalTimeConstantSec);

            _positionCounts += _speedRpm / 60 * CountsPerTurn * elapsedSec;

            if (running && _currentA * 10 > _currentLimitDeciAmps)
            {
                RaiseFault(FaultOvercurrent);
            }
            else if (running && _temperatureC > OverheatingLimitC)
            {
                RaiseFault(FaultOverheating);
            }
        }
    }

    /// <summary>Forces a fault, so a person can try the fault screens during a demo.</summary>
    public void InjectFault(ushort faultCode)
    {
        lock (_lock)
        {
            RaiseFault(faultCode);
        }
    }

    public RegisterError TryReadHolding(ushort start, ushort count, out ushort[] values)
    {
        lock (_lock)
        {
            values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                switch (start + i)
                {
                    case EnableAddress: values[i] = _enable; break;
                    case TargetSpeedAddress: values[i] = (ushort)_targetSpeedRpm; break;
                    case FaultResetAddress: values[i] = 0; break;
                    case MaxSpeedAddress: values[i] = _maxSpeedRpm; break;
                    case AccelTimeAddress: values[i] = _accelTimeMs; break;
                    case DecelTimeAddress: values[i] = _decelTimeMs; break;
                    case CurrentLimitAddress: values[i] = _currentLimitDeciAmps; break;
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
            for (int i = 0; i < values.Length; i++)
            {
                RegisterError error = CheckWrite((ushort)(start + i), values[i]);
                if (error != RegisterError.None)
                {
                    return error;
                }
            }

            for (int i = 0; i < values.Length; i++)
            {
                ApplyWrite((ushort)(start + i), values[i]);
            }

            return RegisterError.None;
        }
    }

    public RegisterError TryReadInput(ushort start, ushort count, out ushort[] values)
    {
        lock (_lock)
        {
            // Going through long keeps the low 32 bits, so the counter wraps past its limit like a
            // real encoder. Casting straight from double to int gives a meaningless value there.
            int position = unchecked((int)(long)Math.Round(_positionCounts));
            values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                switch (start + i)
                {
                    case StatusAddress: values[i] = CurrentStatus(); break;
                    case ActualSpeedAddress: values[i] = (ushort)(short)Math.Round(_speedRpm); break;
                    case MotorCurrentAddress: values[i] = (ushort)Math.Round(_currentA * 10); break;
                    case DriveTemperatureAddress: values[i] = (ushort)Math.Round(_temperatureC * 10); break;
                    case ActiveFaultAddress: values[i] = _activeFault; break;
                    case PositionHighAddress: values[i] = (ushort)((uint)position >> 16); break;
                    case PositionLowAddress: values[i] = (ushort)((uint)position & 0xFFFF); break;
                    default: return RegisterError.NoSuchRegister;
                }
            }

            return RegisterError.None;
        }
    }

    private ushort CurrentStatus()
    {
        if (_activeFault != 0)
        {
            return StatusFault;
        }

        return _enable == 1 ? StatusRunning : StatusDisabled;
    }

    private void RaiseFault(ushort faultCode)
    {
        _activeFault = faultCode;

        // The motor must not restart by itself when the fault is cleared.
        _enable = 0;
    }

    private static RegisterError CheckWrite(ushort address, ushort value)
    {
        bool allowed;
        switch (address)
        {
            case EnableAddress:
            case FaultResetAddress:
                allowed = value <= 1;
                break;
            case TargetSpeedAddress:
                allowed = (short)value is >= -3000 and <= 3000;
                break;
            case MaxSpeedAddress:
                allowed = value is >= 100 and <= 3000;
                break;
            case AccelTimeAddress:
            case DecelTimeAddress:
                allowed = value is >= 10 and <= 5000;
                break;
            case CurrentLimitAddress:
                allowed = value is >= 10 and <= 200;
                break;
            default:
                return RegisterError.NoSuchRegister;
        }

        return allowed ? RegisterError.None : RegisterError.ValueNotAllowed;
    }

    private void ApplyWrite(ushort address, ushort value)
    {
        switch (address)
        {
            case EnableAddress:
                // A faulted drive refuses to start until the fault is cleared.
                _enable = _activeFault == 0 ? value : (ushort)0;
                break;
            case TargetSpeedAddress: _targetSpeedRpm = (short)value; break;
            case FaultResetAddress:
                if (value == 1)
                {
                    _activeFault = 0;
                }

                break;
            case MaxSpeedAddress: _maxSpeedRpm = value; break;
            case AccelTimeAddress: _accelTimeMs = value; break;
            case DecelTimeAddress: _decelTimeMs = value; break;
            case CurrentLimitAddress: _currentLimitDeciAmps = value; break;
        }
    }
}
