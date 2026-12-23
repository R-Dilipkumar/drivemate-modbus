# DriveMate

A Windows desktop app for setting up factory devices from a PC: connect over Modbus TCP, change settings safely, watch live values on a graph, save or load a device's setup, and ask an offline helper about the device's manual. Each device type is a separate plugin.

[![Latest release](https://img.shields.io/github/v/release/R-Dilipkumar/drivemate-modbus)](https://github.com/R-Dilipkumar/drivemate-modbus/releases/latest)
[![Build and test](https://github.com/R-Dilipkumar/drivemate-modbus/actions/workflows/build.yml/badge.svg)](https://github.com/R-Dilipkumar/drivemate-modbus/actions/workflows/build.yml)
![License: MIT](https://img.shields.io/badge/license-MIT-blue)
![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Language: C#](https://img.shields.io/badge/language-C%23-239120)

> **This is a personal learning project, and it has only ever talked to a simulator.**
> There is no real factory hardware involved. The SD-100 servo drive and SR-8 remote I/O module are made-up devices that exist only as software in this repo. DriveMate has never been tested on real hardware, and it isn't made for or connected with any real brand.

## See it working

A run through every feature, at real speed (2 min 25 s):

![DriveMate demo: connecting to the simulated servo drive, changing settings, the live graph, a fault, setups, history, the second plugin and the offline helper](docs/demo/drivemate-demo.gif)

[Watch the same run as a video](https://r-dilipkumar.github.io/drivemate-modbus/), which is sharper.

[A script](build/record-demo.ps1) made these by driving the real app from the release zip, against the real simulator. That's why no mouse pointer appears. The screenshots aren't edited, and the video only adds the caption strip. Every value and answer is what the app really produced in that run. The helper gets some questions wrong, and [those are listed below](#what-it-gets-wrong).

### Step by step

**1. The simulator runs the made-up devices.** It's a separate program on the same PC, and the app talks to it over real Modbus TCP:

```text
DriveMate simulator: made-up devices that exist only as software. No real hardware is involved.
  SD-100 servo drive:     127.0.0.1:1502, unit ID 1
  SR-8 remote I/O module: 127.0.0.1:1503, unit ID 1
```

**2. Connect and change settings.** Each write is read back from the device to confirm it. Here the simulated motor has reached the 1000 rpm it was asked for.

![Settings tab, connected to the simulated SD-100, with writes confirmed and the motor running at 1000 rpm](docs/images/02-settings-running.png)

**3. Watch the live graph.** Motor current spikes each time the motor speeds up, then settles.

![Graph of motor current over the last 60 seconds, with two short spikes](docs/images/03-graph-current.png)

**4. Use the plugin's own screen.** This screen comes from the plugin, not the main app.

![The servo plugin's Drive overview screen, showing Running at 2500 rpm](docs/images/04-plugin-screen.png)

**5. Bad values are refused.** A value outside the limits never gets sent to the device.

![Target speed of 5000 refused as outside the allowed range of -3000 to 3000 rpm](docs/images/05-write-refused.png)

**6. See a fault.** A far too short acceleration time draws too much current in the simulated motor. The drive trips, and the plugin says what to do.

![Drive overview showing fault F004 Overcurrent with advice on fixing it](docs/images/06-fault-f004.png)

**7. Load a saved setup.** The app lists what will change and asks first.

![A dialog asking to apply a setup that changes Current limit from 15 to 7.5 A](docs/images/07-setup-confirm.png)

**8. Check the history.** Faults and setups are kept in a local database, and the optional read-only API can serve them.

![History tab showing the F004 fault, the saved and applied setups, and the local API running](docs/images/08-history.png)

**9. Switch to the second plugin.** The SR-8 has its own screen. Output 1 drives Input 2, and Output 2 makes Analog 2 rise until Input 4 comes on.

![The SR-8 plugin's I/O panel with two outputs and two inputs on](docs/images/09-io-panel.png)

**10. Lose the connection.** After a disconnect, the module's watchdog switches every output off by itself.

![The SR-8 I/O panel showing Watchdog tripped with all outputs off](docs/images/10-io-watchdog.png)

**11. Ask the manual.** The answer comes with its page, and the manual's text sits underneath so you can check it.

![The Helper tab answering how to fix F004, citing page 7 and showing that page's text](docs/images/11-helper-answer.png)

**12. Ask about something that isn't there.** A code the manual never mentions is refused by plain code, before any AI runs.

![The Helper tab refusing a question about fault F099, because the manual doesn't mention it](docs/images/12-helper-refused-code.png)

Here the search can't rule the question out, so it reaches the AI model, and the model says the manual doesn't cover it.

![The Helper tab refusing a question about which motor cable to use](docs/images/13-helper-refused-model.png)

## Download

1. Download `DriveMate-win-x64.zip` from the [latest release](https://github.com/R-Dilipkumar/drivemate-modbus/releases/latest). It's about 130 MB and includes .NET, so there's nothing else to install. It's made for 64-bit Windows 10 version 2004 or later.
2. Unzip it and start `simulator\DriveMate.Simulator.exe`.
3. Start `DriveMate.App.exe`.
4. For written answers from the helper, also download the 2.4 GB AI model by running `get-model.ps1` from the same folder. See [Ask the helper](#ask-the-helper).

The app isn't signed, so Windows may warn you before it runs. The zip has only been run on one Windows 11 PC so far.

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
- **Offline helper** on the **Helper** tab: ask a question, and it answers from the selected device's PDF manual and shows the page. If the manual doesn't cover the question, it says so. See [Offline helper](#offline-helper).
- **A simulated servo drive** with a simple motor model. Too short an acceleration time draws too much current and trips fault F004, just as a real drive's protection would.
- **A simulated remote I/O module.** Its watchdog turns all outputs off if it hears nothing for 2 seconds, which is a common safety idea in real modules.
- **Wrong device detection:** connecting with the wrong device type selected gives a clear message and disconnects.
- **Lost connections** are reported, and the app marks itself disconnected rather than leaving old values on screen.

## Try it

Use the [download](#download) above, or run it from source, which needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

To run from source, start the simulator in one terminal. It runs the servo drive on port `1502` and the I/O module on port `1503`:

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

### Ask the helper

Without the AI model, the helper still finds and shows the right parts of the manual. To get written answers too, download the model once. It's about 2.4 GB, and the script checks the file's hash before using it:

```bash
powershell -ExecutionPolicy Bypass -File build/get-model.ps1
```

In the zip's folder, the script is `get-model.ps1`, with no `build/`.

Then open the **Helper** tab, with the SD-100 selected, and try these. You don't need to be connected.

| Ask | What happens |
|---|---|
| `How do I fix F004?` | An answer, with page 7 and its text underneath |
| `What does fault F099 mean?` | Refused at once, because the manual never mentions F099 |
| `What is the warranty period?` | Refused at once, because the manual doesn't cover it |
| `Which cable should I use for the motor?` | The search can't rule this out, so the AI model itself says the manual doesn't cover it |

## Offline helper

The manuals in [docs/manuals](docs/manuals) were written for this project, about the made-up devices. Each plugin ships its manual as a PDF.

### How it answers

1. **Reading the PDF.** A PDF only stores letters at positions, so paragraphs and headings are worked out from letter sizes and line gaps. Each paragraph keeps its page number.
2. **Searching.** Keyword search with SQLite's full text search finds the closest paragraphs.
3. **Deciding if the manual covers the question.** Plain code does this before any AI runs. A code like `F099` must appear in the manual, and enough of the question's rarer words must appear in one paragraph.
4. **Writing the answer.** A small AI model, [Phi-4-mini](https://huggingface.co/unsloth/Phi-4-mini-instruct-GGUF) running through [LLamaSharp](https://github.com/SciSharp/LLamaSharp), gets the matching sections. It's told to use only those, and to say so if they don't answer the question.
5. **Checking the answer.** Every number and code in the answer must appear in the text it was given, or the answer is thrown away and the manual text is shown instead.
6. **Showing the source.** The page comes from the PDF, and code picks it by comparing the answer's words with each section. The model is never asked for a page. The manual's text appears under the answer, so you can check it.

### What was measured

These results are from one PC (Intel i5-12450H, 15.6 GB of memory, running on the processor only). The questions and expected answers are in [tests/DriveMate.Tests/HelperQuestions](tests/DriveMate.Tests/HelperQuestions).

There are two question sets, both written before any of them was run. The search limit and the AI's instructions were adjusted using the first set. The second set was then run once, with nothing changed afterward, so it's the fairer result. Answers were graded by hand.

| | First set (used for adjusting) | Second set (run once) |
|---|---|---|
| Right | 31 of 33 | 23 of 27 |
| Partly right | 1 | 1 |
| Wrong | 1 | 2 |
| Wrongly refused | 0 | 1 |
| Correctly refused, when the manual doesn't cover it | 18 of 18 | 16 of 16 |

- **Speed:** a median of about 11 seconds per answer, and about 20 seconds at worst. Questions refused by the code take almost no time.
- **Memory:** about 3 GB while the model is loaded. It loads when you ask the first question.
- **Choosing the model:** Phi-4-mini and Gemma 4 E2B both ran the second set. Gemma got 24 right and 1 wrong, but it gave an answer to 1 of the 16 questions it should have refused. Phi-4-mini was chosen because it never did that, and because "say so, don't guess" is the helper's main rule. The gap is about one question each way, so this doesn't show that either model is better overall.

### What it gets wrong

- **A real number for the wrong thing gets through.** Asked for the longest analog filter time, it said 1000 ms when the manual says 5000 ms. The number check can't catch this, because 1000 does appear in the manual. Check the page.
- **It can answer a different question.** Asked "How do I stop the motor?", it explained how to reset a fault.
- **Different words can miss.** Keyword search doesn't know that "stop the motor" means setting Enable to 0.

### Limits

- **Only tested on these manuals.** They're short, simple text PDFs that we wrote, and we wrote the questions too. Tables, pictures, columns and real manuals are untested, so these results don't predict how it would do on them.
- **Scanned manuals can't be read.** The helper says so and doesn't try.
- **If the model or AI library can't load,** the helper says so and still shows the closest parts of the manual. This was tested with a damaged model file and with the library removed.
- **No internet use seen.** The model is a file on your PC. While it answered two questions in the recorded run, the only network address the app used was this PC's own (`127.0.0.1`), checked repeatedly during each answer with `Get-NetTCPConnection`. That's a check on one PC, not a full audit. Downloading the model does need the internet.
- **Processor only.** This keeps it working on PCs without a suitable graphics card. In one test on the RTX 2050 it took about 2 seconds per answer, but the app doesn't use a graphics card.
- **Stop.** The screen stops at once, but the model finishes reading the prompt in the background, so the next answer can take longer. It took 27 seconds in one test.
- **Not a safety tool.** AI answers can be wrong. The helper is only for these made-up devices.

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
- **Helper:** `DriveMate.Assistant` reads manuals with [PdfPig](https://github.com/UglyToad/PdfPig), searches them and makes the checks, and it can be tested without an AI model. `DriveMate.Assistant.Llm` runs the model. A plugin only has to say where its manual is.

### Adding a device type

1. Add a folder such as `src/Plugins/DriveMate.Plugins.MyDevice`, holding a `.csproj` with the same name. The shared settings in `src/Plugins` do the rest.
2. Add a class implementing `IDevicePlugin`.
3. Build. The plugin copies itself to the app's `plugins` folder, and the app finds it at startup.

The remote I/O module was added this way, in one commit that changed no files in the main app, Core, Connection or Contracts. To check it yourself:

```bash
git show --stat --format=%s 50db4b9 -- src/DriveMate.App src/DriveMate.Core src/DriveMate.Connection src/DriveMate.Contracts
```

That prints nothing, because the commit touched none of those folders. (Leave out everything from `--` on to see what it did change.) Preparing for it took one earlier commit, which made the simulator able to host any device and fixed what happens when you connect to the wrong one. Tests also fail if the main app ever references a plugin or mentions a device type in its source code.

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
- The helper: reading PDFs, search, odd input, the coverage check, and answers with made-up numbers, using a fake model. The search results must stay as good as when they were measured.
- The real AI model, in one test. It's skipped on any PC without the model, and that includes GitHub Actions.

Every push runs a [build on GitHub Actions](https://github.com/R-Dilipkumar/drivemate-modbus/actions/workflows/build.yml): build, run all the tests, then build the downloadable zip.

To measure the helper yourself, run this from the repo root. Add the path to a model file after the question file to measure the AI answers too:

```bash
dotnet run --project tools/DriveMate.HelperEval -- tests/DriveMate.Tests/HelperQuestions/holdout.json
```

To rebuild a manual's PDF after changing its text:

```bash
dotnet run --project tools/DriveMate.ManualBuilder -- docs/manuals/sd100-manual.txt src/Plugins/DriveMate.Plugins.ServoDrive/manual.pdf
```

To build that zip yourself:

```bash
powershell -ExecutionPolicy Bypass -File build/publish.ps1
```

It creates `artifacts/DriveMate-win-x64.zip`, about 130 MB, with .NET included, so no separate install is needed to run it. The AI model isn't in the zip.

To make the screenshots and demo video again, after building the zip and downloading the model, and with [ffmpeg](https://ffmpeg.org/) installed:

```bash
powershell -ExecutionPolicy Bypass -File build/record-demo.ps1
```

## Plan

1. Simulated device, connection, reading and changing settings (done)
2. First plugin, live graph, saving and loading setups (done)
3. More unit tests and GitHub Actions (done)
4. Second plugin, to show new device types need no main app changes (done)
5. Database, fault logs and a small read-only local API (done)
6. Offline AI helper that answers from a sample manual, with page numbers (done)
7. Downloadable release, screenshots and a short demo (done)

## License

[MIT](LICENSE). Copyright (c) 2026 Dilipkumar R.
