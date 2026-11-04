# DriveMate

A Windows desktop app for setting up factory devices from a PC: connect over Modbus TCP, then read and safely change a device's settings.

![License: MIT](https://img.shields.io/badge/license-MIT-blue)
![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Language: C#](https://img.shields.io/badge/language-C%23-239120)

> **This is a personal learning project, and it has only ever talked to a simulator.**
> There is no real factory hardware involved. The SD-100 servo drive is a made-up device that exists only as software in this repo. DriveMate has never been tested on a real drive, and it isn't made for or connected with any real brand.

## Status

Work in progress. Step 1 of 7 is done. There is no download yet, so for now you build it from source.

## What works today

- Connect to a device over real Modbus TCP, with clear errors if it can't be reached.
- See live values, refreshed 4 times a second: speed, current, temperature, active fault and position.
- Change settings. Each write goes through these checks:
  - Values outside the allowed range, or that can't be stored exactly, are refused before anything is sent.
  - The device can also refuse a write, and the refusal is shown.
  - The value is read back afterward to confirm the device really holds it.
- A simulated servo drive with a simple motor model. Too short an acceleration time draws too much current and trips fault F004, just as a real drive's protection would.
- If the device stops or stops answering, the app shows the error and marks itself disconnected rather than leaving old values on screen.

## Try it

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

Start the simulator in one terminal:

```bash
dotnet run --project src/DriveMate.Simulator
```

Start the app in a second terminal:

```bash
dotnet run --project src/DriveMate.App
```

Press **Connect**, then try this:

1. Set **Target speed** to `1000`, then **Enable** to `1`. The speed climbs under Live values.
2. Set **Current limit** to `99`. It's refused, because the limit is 20 A.
3. Set **Acceleration time** to `10`, then **Target speed** to `3000`. The drive trips: Active fault shows `4`, which means F004.
4. Set **Fault reset** to `1`. The fault clears, and the motor stays stopped until you enable it again.
5. Close the simulator. The app reports the lost connection.

In the simulator window, pressing `4` or `2` forces fault F004 or F002, and `Q` quits.

## How it works

```text
DriveMate.App  ──>  DriveMate.Connection  ──>  DriveMate.Contracts
(screens)           (Modbus, value checks)     (shared definitions)
                           │                          ^
                     Modbus TCP                       │
                           │                  DriveMate.Plugins.ServoDrive
                           v                  (the drive's list of settings)
                    DriveMate.Simulator
                    (motor model, a separate program)
```

- **Device data:** a device type is described by a list of settings, each with its register address, scale, unit and limits.
- **Screens:** they use the MVVM pattern, so screen logic is plain C# with no window controls in it.
- **Modbus library:** [NModbus](https://github.com/NModbus/NModbus) sits behind our own `IDeviceConnection` interface, so the rest of the app doesn't depend on it.

## Good to know

- **Simulator only.** The motor model's numbers are chosen to behave sensibly, not to match any real motor.
- **Same library on both sides.** The app and the simulator both use NModbus, so this doesn't yet prove DriveMate works with other Modbus devices.
- **No security in Modbus.** Modbus TCP has no login or encryption, so the simulator only listens on your own PC.
- **Limits are not safety.** The checks here help catch mistakes in a demo. They aren't a safety system.
- **Status values are plain numbers for now.** For example, fault F004 shows as `4`.

## Build from source

```bash
dotnet build
```

Run the tests, which include real Modbus exchanges with the simulator over a local socket:

```bash
dotnet test
```

## Plan

1. Simulated device, connection, reading and changing settings (done)
2. First plugin, live graph, saving and loading setups
3. More unit tests and GitHub Actions
4. Second plugin, to show new device types need no main app changes
5. Database, fault logs and a small read-only local API
6. Offline AI helper that answers from a sample manual, with page numbers
7. Downloadable release, screenshots and a short demo

## License

[MIT](LICENSE). Copyright (c) 2026 Dilipkumar R.
