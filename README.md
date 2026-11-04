# DriveMate

A Windows desktop app for setting up factory devices from a PC: connect over Modbus TCP, change settings safely, watch live values on a graph, and save or load a device's setup. Each device type is a separate plugin.

[![Build and test](https://github.com/R-Dilipkumar/drivemate-modbus/actions/workflows/build.yml/badge.svg)](https://github.com/R-Dilipkumar/drivemate-modbus/actions/workflows/build.yml)
![License: MIT](https://img.shields.io/badge/license-MIT-blue)
![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Language: C#](https://img.shields.io/badge/language-C%23-239120)

> **This is a personal learning project, and it has only ever talked to a simulator.**
> There is no real factory hardware involved. The SD-100 servo drive and SR-8 remote I/O module are made-up devices that exist only as software in this repo. DriveMate has never been tested on real hardware, and it isn't made for or connected with any real brand.

## Status

Work in progress. Step 5 of 7 is done. There is no public download yet, so for now you build it from source.

## What works today

- **Connect** to a device over real Modbus TCP, with clear errors if it can't be reached.
- **Plugins:** each device type is loaded at runtime from its own folder, and the main app has no reference to any of them in code. A broken plugin is reported without stopping the app.
- **Two device types:** a servo drive and a remote I/O module, each with its own settings and screen.
- **Change settings.** Each write goes through these checks:
  - Values outside the allowed range, or that can't be stored exactly, are refused before anything is sent.
  - The device can also refuse a write, and the refusal is shown.
  - The value is read back afterward to confirm the device really holds it.
- **Live values**, with words for status and fault codes, such as `F004 Overcurrent`.
- **Live graph** of the last 60 seconds, for any numeric live value.
- **Each plugin's own screen:**
  - Servo drive: state, fault advice, speed, and Start, Stop and Reset buttons.
  - Remote I/O: input lamps, output switches, analog bars and a watchdog warning.
- **Save and load setups** as JSON files:
  - A setup holds configuration only. Enable and Target speed are never saved, so loading a setup can't start a motor.
  - The whole file is checked first, and it's refused if damaged, meant for another device, or holding values outside the limits.
  - You see a list of what will change and confirm it first.
  - The servo drive refuses it while running.
  - If a write fails partway, the app says exactly how far it got.
- **Fault log and setup history** in a local SQLite database, on the **History** tab:
  - Each fault is logged with when it was seen to start and clear, plus totals for each kind of fault. A plugin marks which of its values shows a fault, so the main app needs no device knowledge.
  - Each saved or applied setup is logged with its values, including old and new values for what changed.
  - If the database is damaged or can't be written, the app says so and the device keeps working.
- **A small local REST API**, off by default, that lets scripts on this PC read the history. See [Local API](#local-api).
- **A simulated servo drive** with a simple motor model. Too short an acceleration time draws too much current and trips fault F004, just as a real drive's protection would.
- **A simulated remote I/O module.** Its watchdog turns all outputs off if it hears nothing for 2 seconds, which is a common safety idea in real modules.
- **Wrong device detection:** connecting with the wrong device type selected gives a clear message and disconnects.
- **Lost connections** are reported, and the app marks itself disconnected rather than leaving old values on screen.

## Try it

You need Windows 10 version 2004 or later, and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

Start the simulator in one terminal. It runs the servo drive on port `1502` and the I/O module on port `1503`:

```bash
dotnet run --project src/DriveMate.Simulator
```

Start the app in a second terminal:

```bash
dotnet run --project src/DriveMate.App
```

### Servo drive

The SD-100 is selected at the start. Press **Connect**, then try this on the **Settings** tab:

1. Set **Target speed** to `1000`, then **Enable** to `1`. The speed climbs under Live values.
2. Open the **Graph** tab and watch the speed. Pick **Motor current** to see the spike as it accelerates.
3. On the **Drive overview** tab, press **Stop**.
4. Back on **Settings**, change **Current limit** to `7.5`, then press **Save setup...**.
5. Change **Current limit** to `15`, then press **Load setup...** and pick your file. Confirm the change, and the limit returns to `7.5`.
6. Set **Acceleration time** to `10` and **Target speed** to `3000`, then press **Start** on **Drive overview**. The drive trips with F004 and shows advice. Press **Reset fault**.
7. Press **Disconnect**.

### Remote I/O module

Pick **SR-8 remote I/O module** under Device, set **Port** to `1503`, and press **Connect**. Then, on the **I/O panel** tab:

1. Switch on **Output 1**. **Input 2** comes on, as if wired to it.
2. Switch on **Output 2**. Analog 2 rises slowly, and **Input 4** comes on once it passes 5 V.
3. Open **Graph** and watch **Analog 1** and **Analog 2**.
4. Press **Disconnect**, wait 3 seconds, and press **Connect**. The watchdog has tripped and all outputs are off. Press **Reset watchdog**.

If you try to connect with the wrong device selected, the app tells you. That attempt still counts as hearing from the module, so its watchdog may then trip. Press **Reset watchdog** if it does.

In the simulator window, pressing `4` or `2` forces servo fault F004 or F002, `3` flips I/O Input 3, and `Q` quits.

### History and the local API

1. After trying the steps above, open the **History** tab. Your faults and setups are there, and they're still there after restarting the app.
2. Click a row under **Setup history** to see the settings in that event.
3. Press **Start API**, then run this in a terminal:

```bash
curl http://127.0.0.1:5780/api/faults/summary
```

## Local API

It's off until you press **Start API** on the History tab, and it stops when you press **Stop API** or close the app.

| Request | Returns |
|---|---|
| `GET /api` | What's available |
| `GET /api/faults?device=&activeOnly=false&limit=100` | Faults, newest first |
| `GET /api/faults/summary?device=` | Count and total time for each kind of fault |
| `GET /api/setups?device=&limit=100` | Setup events, newest first |
| `GET /api/setups/{id}` | One setup event with its values |

`device` is a device type, such as `sample.servo.sd100`. `limit` can be from 1 to 1000.

It's limited on purpose:

- **Read-only.** Any other kind of request gets a 405 error, and it has no way to reach a device.
- **This PC only.** It listens on `127.0.0.1`, so other computers can't connect.
- **No login.** Any program on this PC can read the history while it's running.
- **Host checking.** Requests addressed to any name other than `localhost` or `127.0.0.1` are refused, which blocks DNS rebinding, where a website tries to reach services on your PC.

## How it works

```text
DriveMate.App ──> DriveMate.Core ──> DriveMate.Connection ──> DriveMate.Contracts
(window, graph)   (plugin loader,    (Modbus, value checks)   (the agreement plugins follow)
                   setup files)              │                       ^
                        :                Modbus TCP                  │
                        :                    │                       │
                   loaded at runtime         v                       │
                        :             DriveMate.Simulator            │
                        v             (a separate program)           │
                  plugins\DriveMate.Plugins.ServoDrive ──────────────┤
                  plugins\DriveMate.Plugins.SimpleRemoteIo ──────────┘
```

- **Device data:** a plugin mainly lists its settings, each with a register address, scale, unit and limits. The main app draws the standard screens from that list.
- **Plugin loading:** each plugin gets its own [AssemblyLoadContext](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support), a private space for its libraries. The app looks for a class implementing `IDevicePlugin` in each folder under `plugins`.
- **Screens:** they use the MVVM pattern, so screen logic is plain C# with no window controls in it.
- **Modbus library:** [NModbus](https://github.com/NModbus/NModbus) sits behind our own `IDeviceConnection` interface, so the rest of the app doesn't depend on it.
- **Database:** SQLite through [Microsoft.Data.Sqlite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/), with plain SQL in `DriveMate.Data`. Numbered steps upgrade older database files. It's stored in `%LOCALAPPDATA%\DriveMate\history.db`.
- **Local API:** ASP.NET Core minimal API in `DriveMate.Api`.
- **Graph:** [ScottPlot](https://github.com/ScottPlot/ScottPlot).

### Adding a device type

1. Add a folder such as `src/Plugins/DriveMate.Plugins.MyDevice`, holding a `.csproj` with the same name. The shared settings in `src/Plugins` do the rest.
2. Add a class implementing `IDevicePlugin`.
3. Build. The plugin copies itself to the app's `plugins` folder, and the app finds it at startup.

The remote I/O module was added this way, in one commit that changed no files in the main app, Core, Connection or Contracts. To check it yourself:

```bash
git show --stat --format=%s 50db4b9 -- src/DriveMate.App src/DriveMate.Core src/DriveMate.Connection src/DriveMate.Contracts
```

That prints only the commit's title, with no files listed, because it touched none of those folders. Preparing for it took one earlier commit, which made the simulator able to host any device and fixed what happens when you connect to the wrong one. Tests also fail if the main app ever references a plugin or mentions a device type in its source code.

### Rule for plugin screens

A plugin's XAML may only use its own files or libraries held by the main app. WPF finds XAML libraries by name across all loaded plugins ([dotnet/wpf#1700](https://github.com/dotnet/wpf/issues/1700)). In a test, two plugins that each carried the same library crashed with an `InvalidCastException`. A permanent test now loads every plugin first, then opens each screen twice.

## Good to know

- **Simulator only.** The motor model's numbers are chosen to behave sensibly, not to match any real motor.
- **Other Modbus software, not other devices.** Tests check the app and simulator against hand-written Modbus bytes and against [FluentModbus](https://github.com/Apollo3zehn/FluentModbus), a separate library. It has never been tested against a physical Modbus device.
- **Fault times are when the app saw them.** Faults are found by polling, so one that starts and clears between readings is missed, and a fault that clears while disconnected is logged as clearing when the app reconnects. If you never reconnect, it stays open in the log.
- **Plain history file.** The database isn't encrypted, and anyone with access to your Windows account can read or delete it. It's a convenience, not a tamper-proof audit record.
- **Registers only.** DriveMate reads and writes holding and input registers. It doesn't support Modbus coils or discrete inputs, which many real I/O modules use, so the SR-8 keeps each channel in a register.
- **No auto-detection.** You pick the device type and port yourself.
- **No security in Modbus.** Modbus TCP has no login or encryption, so the simulator only listens on your own PC.
- **Limits are not safety.** The checks here help catch mistakes in a demo. They aren't a safety system.
- **Plugins are trusted code.** A plugin runs inside the app with the same rights, so only install plugins you trust. A bad plugin file is reported, but a bug in a running plugin can still crash the app.

## Build from source

```bash
dotnet build
```

Run the tests:

```bash
dotnet test
```

They cover:

- Value conversion, limit checks and read-back.
- The motor and I/O models, including faults and the watchdog.
- Real Modbus exchanges with the simulator over a local socket.
- The exact bytes sent and received, checked by hand against the Modbus standard.
- Working both ways with FluentModbus, a separate library.
- Plugin loading and plugin screens.
- Setup files, including damaged and hand-edited ones.
- The database: upgrades, constraints, transactions, SQL injection attempts, and reading while writing.
- The local API over real HTTP, including refusing writes and other host names.
- The main window's logic, with no window on screen.

Every push runs a [build on GitHub Actions](https://github.com/R-Dilipkumar/drivemate-modbus/actions/workflows/build.yml): build, run all the tests, then build the downloadable zip.

To build that zip yourself:

```bash
powershell -ExecutionPolicy Bypass -File build/publish.ps1
```

It creates `artifacts/DriveMate-win-x64.zip`, about 120 MB, with .NET included, so no separate install is needed to run it.

## Plan

1. Simulated device, connection, reading and changing settings (done)
2. First plugin, live graph, saving and loading setups (done)
3. More unit tests and GitHub Actions (done)
4. Second plugin, to show new device types need no main app changes (done)
5. Database, fault logs and a small read-only local API (done)
6. Offline AI helper that answers from a sample manual, with page numbers
7. Downloadable release, screenshots and a short demo

## License

[MIT](LICENSE). Copyright (c) 2026 Dilipkumar R.
