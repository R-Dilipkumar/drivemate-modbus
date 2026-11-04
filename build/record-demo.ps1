# Drives the real app from the release zip, against the real simulator, and records what happens:
#   docs/images/*.png          Screenshots of the window, not edited in any way.
#   docs/demo/drivemate-demo.mp4 and .gif   The same run at real speed, with a caption strip added below the window.
#
# Nothing is mocked. The answers and values shown are whatever the app really produced in this run.
# It needs artifacts\DriveMate-win-x64.zip (build/publish.ps1), the AI model (build/get-model.ps1) and ffmpeg.
# The app runs from C:\DriveMateDemo so that no personal folder names appear in the pictures.
#   powershell -ExecutionPolicy Bypass -File build/record-demo.ps1

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing;
using System.Drawing.Imaging; using System.Drawing.Text; using System.Globalization; using System.IO;
using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class DemoRecorder {
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);

  const int CaptionHeight = 46;
  public static volatile string Caption = "";
  public static long Overlay;
  static Thread thread; static volatile bool running; static IntPtr window; static string folder; static int interval;

  static Bitmap Capture(IntPtr h, out RECT r) {
    GetWindowRect(h, out r);
    var bmp = new Bitmap(r.R - r.L, r.B - r.T);
    using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
    return bmp;
  }
  public static void SaveShot(IntPtr h, string path) { RECT r; using (var bmp = Capture(h, out r)) bmp.Save(path, ImageFormat.Png); }

  static void SaveFrame(string path) {
    RECT r; using (var shot = Capture(window, out r))
    using (var frame = new Bitmap(shot.Width, shot.Height + CaptionHeight))
    using (var g = Graphics.FromImage(frame))
    using (var font = new Font("Segoe UI", 12f, FontStyle.Regular)) {
      g.Clear(Color.FromArgb(31, 41, 51));
      g.DrawImage(shot, 0, 0, shot.Width, shot.Height);
      long overlay = Interlocked.Read(ref Overlay);
      if (overlay != 0) { RECT d; using (var dialog = Capture(new IntPtr(overlay), out d)) g.DrawImage(dialog, d.L - r.L, d.T - r.T, dialog.Width, dialog.Height); }
      g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
      var box = new RectangleF(14, shot.Height, shot.Width - 28, CaptionHeight);
      using (var format = new StringFormat { LineAlignment = StringAlignment.Center })
        g.DrawString(Caption, font, Brushes.White, box, format);
      frame.Save(path, ImageFormat.Png);
    }
  }
  static void Loop() {
    var clock = Stopwatch.StartNew(); var stamps = new List<double>(); long next = 0;
    while (running) {
      stamps.Add(clock.Elapsed.TotalSeconds);
      SaveFrame(Path.Combine(folder, string.Format("frame{0:D5}.png", stamps.Count)));
      next += interval;
      long wait = next - clock.ElapsedMilliseconds;
      if (wait > 0) Thread.Sleep((int)wait);
    }
    stamps.Add(clock.Elapsed.TotalSeconds);
    // Real time per frame, so a busy processor can't make the video run faster than the app really did.
    var list = new StringBuilder("ffconcat version 1.0\n");
    for (int i = 0; i + 1 < stamps.Count; i++)
      list.AppendFormat(CultureInfo.InvariantCulture, "file frame{0:D5}.png\nduration {1:0.000}\n", i + 1, stamps[i + 1] - stamps[i]);
    list.AppendFormat("file frame{0:D5}.png\n", stamps.Count - 1);
    File.WriteAllText(Path.Combine(folder, "frames.ffconcat"), list.ToString());
  }
  public static void Start(IntPtr h, string dir, int intervalMs) { window = h; folder = dir; interval = intervalMs; running = true; thread = new Thread(Loop); thread.IsBackground = true; thread.Start(); }
  public static void Stop() { running = false; thread.Join(); }

  static IntPtr Find(IntPtr dialog, int id, string cls) {
    IntPtr found = IntPtr.Zero;
    EnumChildWindows(dialog, (h, l) => {
      var s = new StringBuilder(64); GetClassName(h, s, 64);
      if (GetDlgCtrlID(h) == id && s.ToString() == cls) { found = h; return false; }
      return true;
    }, IntPtr.Zero);
    return found;
  }
  public static bool SetFileName(IntPtr dialog, string path) {
    IntPtr edit = Find(dialog, 1148, "Edit");
    if (edit == IntPtr.Zero) edit = Find(dialog, 1001, "Edit");
    if (edit == IntPtr.Zero) return false;
    SendMessage(edit, 0x000C, IntPtr.Zero, path);
    return true;
  }
  public static bool ClickId(IntPtr dialog, int id) {
    IntPtr button = Find(dialog, id, "Button");
    return button != IntPtr.Zero && PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero);
  }
}
'@

$root = Split-Path $PSScriptRoot -Parent
$zip = Join-Path $root 'artifacts\DriveMate-win-x64.zip'
$images = Join-Path $root 'docs\images'
$demo = Join-Path $root 'docs\demo'
$realModels = Join-Path $env:LOCALAPPDATA 'DriveMate\models'
$modelName = 'Phi-4-mini-instruct-Q4_K_M.gguf'

$base = 'C:\DriveMateDemo'
$appFolder = "$base\app"
$data = "$base\data"
$junction = "$data\models"
$frames = "$base\frames"
$setupFile = "$base\servo-setup.json"

$A = [System.Windows.Automation.AutomationElement]
$Tree = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

function Cond($prop, $value) { New-Object System.Windows.Automation.PropertyCondition($prop, $value) }
function ByName($name) { $e = $win.FindFirst($Tree::Descendants, (Cond $A::NameProperty $name)); if (-not $e) { throw "Element not found: $name" }; $e }
function ById($id) { $e = $win.FindFirst($Tree::Descendants, (Cond $A::AutomationIdProperty $id)); if (-not $e) { throw "Element not found: $id" }; $e }
function Press($name) { (ByName $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Toggle($name) { (ByName $name).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
function SetValue($name, $text) { (ByName $name).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
function SetById($id, $text) { (ById $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
function SelectTab($name) { (ByName $name).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 500 }
function WriteSetting($name, $value) { SetValue "New value for $name" $value; Press "Write $name"; Start-Sleep -Milliseconds 800 }
function Status() { ($win.FindAll($Tree::Children, (Cond $A::ControlTypeProperty $CT::Text)) | ForEach-Object { $_.Current.Name } | Select-Object -Last 1) }
function PickFrom($boxId, $name) {
    $box = ById $boxId
    $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep -Milliseconds 400
    $item = $box.FindAll($Tree::Descendants, (Cond $A::ControlTypeProperty $CT::ListItem)) | Where-Object { $_.Current.Name -like "*$name*" } | Select-Object -First 1
    if (-not $item) { throw "Not in the list: $name" }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse(); Start-Sleep -Milliseconds 400
}
function Say($caption, $holdSeconds = 0) { [DemoRecorder]::Caption = $caption; if ($holdSeconds -gt 0) { Start-Sleep -Seconds $holdSeconds } }
function Shot($file) { [DemoRecorder]::SaveShot([IntPtr]$win.Current.NativeWindowHandle, (Join-Path $images $file)) }
function WaitForDialog($titlePart) {
    $until = (Get-Date).AddSeconds(8); $d = $null
    while (-not $d -and (Get-Date) -lt $until) {
        $d = $win.FindAll($Tree::Children, (Cond $A::ControlTypeProperty $CT::Window)) | Where-Object { $_.Current.Name -like "*$titlePart*" } | Select-Object -First 1
        if (-not $d) { Start-Sleep -Milliseconds 200 }
    }
    if (-not $d) { throw "Dialog did not appear: $titlePart" }
    [IntPtr]$d.Current.NativeWindowHandle
}
function ChooseFile($titlePart, $path) {
    $h = WaitForDialog $titlePart
    $until = (Get-Date).AddSeconds(10); $set = $false
    while (-not $set -and (Get-Date) -lt $until) { $set = [DemoRecorder]::SetFileName($h, $path); if (-not $set) { Start-Sleep -Milliseconds 300 } }
    if (-not $set) { throw 'File name box not found' }
    Start-Sleep -Milliseconds 300
    if (-not [DemoRecorder]::ClickId($h, 1)) { throw 'OK button not found' }
    Start-Sleep -Seconds 1
}
function Ask($question) {
    SetById 'QuestionBox' $question
    Press 'Ask'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $remote = @{}
    while ($true) {
        $outcome = (ById 'OutcomeTextBlock').Current.Name
        if ($outcome -and $outcome -ne 'Working on it...') { break }
        if ($timer.Elapsed.TotalSeconds -gt 120) { throw "No answer in time: $question" }
        Get-NetTCPConnection -OwningProcess $app.Id -ErrorAction SilentlyContinue | ForEach-Object { $remote["$($_.RemoteAddress)"] = 1 }
    }
    $answer = (ById 'AnswerBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    $pages = (ById 'SourcesList').FindAll($Tree::Descendants, (Cond $A::ControlTypeProperty $CT::Text)) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -like 'Page *' }
    "  [$([Math]::Round($timer.Elapsed.TotalSeconds, 1)) s] $question"
    "    $outcome | $answer | $($pages -join ' / ')"
    "    network addresses seen while answering: $($remote.Keys -join ', ')"
}
function RemoveDemoFolder {
    # A junction must go first and on its own. Removing it recursively could delete the real model.
    if (Test-Path $junction) { cmd /c rmdir "$junction" | Out-Null }
    if (Test-Path $base) { Remove-Item $base -Recurse -Force }
}

if (-not (Test-Path $zip)) { throw "Build the zip first: $zip" }
if (-not (Test-Path (Join-Path $realModels $modelName))) { throw 'Install the AI model first with build/get-model.ps1.' }

Get-Process DriveMate.App, DriveMate.Simulator -ErrorAction SilentlyContinue | Stop-Process -Force
RemoveDemoFolder
New-Item -ItemType Directory -Force $data, $frames, $images, $demo | Out-Null
cmd /c mklink /J "$junction" "$realModels" | Out-Null
Expand-Archive $zip $appFolder

try {
    $env:DRIVEMATE_DATA_FOLDER = $data

    # In its own console window, so that the simulator can be pictured too.
    $console = Start-Process conhost.exe -ArgumentList "`"$appFolder\simulator\DriveMate.Simulator.exe`"" -PassThru
    Start-Sleep -Seconds 3
    $console.Refresh()
    if ($console.MainWindowHandle -ne [IntPtr]::Zero) {
        [DemoRecorder]::SaveShot($console.MainWindowHandle, (Join-Path $images '01-simulator.png'))
    }
    else {
        'The simulator window could not be pictured.'
    }

    $app = Start-Process "$appFolder\DriveMate.App.exe" -PassThru
    $until = (Get-Date).AddSeconds(30); $win = $null
    while (-not $win -and (Get-Date) -lt $until) {
        Start-Sleep -Milliseconds 500
        $win = $A::RootElement.FindFirst($Tree::Children, (Cond $A::ProcessIdProperty $app.Id))
    }
    if (-not $win) { throw 'App window not found' }
    Start-Sleep -Seconds 2

    [DemoRecorder]::Start([IntPtr]$win.Current.NativeWindowHandle, $frames, 200)

    Say 'DriveMate, with the simulator running on this PC. There is no real hardware in this demo: the devices exist only as software.' 5

    Say 'Connect to the simulated SD-100 servo drive over Modbus TCP.'
    Press 'Connect'; Start-Sleep -Seconds 3
    "Connect: $(Status)"

    Say 'Change settings: Target speed 1000 rpm, then Enable 1. Each write is read back to confirm the device holds it.'
    WriteSetting 'Target speed' '1000'
    WriteSetting 'Enable' '1'
    Start-Sleep -Seconds 3
    Shot '02-settings-running.png'

    Say 'The live graph: motor current spikes briefly when the speed changes.'
    SelectTab 'Graph'
    PickFrom 'GraphValueBox' 'Motor current'
    Start-Sleep -Seconds 2
    SelectTab 'Settings'
    WriteSetting 'Target speed' '2500'
    SelectTab 'Graph'
    Start-Sleep -Seconds 5
    Shot '03-graph-current.png'

    Say "The plugin's own screen. The main app only knows it as some window content from the plugin."
    SelectTab 'Drive overview'
    Start-Sleep -Seconds 4
    Shot '04-plugin-screen.png'

    Say 'A value outside the limits is refused before anything is sent to the device.'
    SelectTab 'Settings'
    WriteSetting 'Target speed' '5000'
    Start-Sleep -Seconds 4
    Shot '05-write-refused.png'

    Say 'Stop, then set a far too short acceleration time. Starting now draws too much current in the simulated motor.'
    WriteSetting 'Enable' '0'
    WriteSetting 'Acceleration time' '10'
    WriteSetting 'Target speed' '3000'
    Start-Sleep -Seconds 2
    SelectTab 'Drive overview'
    Press 'Start'
    Start-Sleep -Seconds 2
    Say 'The simulated drive trips with fault F004, and the plugin explains what to do.' 4
    Shot '06-fault-f004.png'
    Press 'Reset fault'
    Start-Sleep -Seconds 2

    Say 'Save the setup to a file. A setup never holds Enable, so loading one cannot start the motor.'
    SelectTab 'Settings'
    WriteSetting 'Acceleration time' '500'
    WriteSetting 'Target speed' '500'
    WriteSetting 'Current limit' '7.5'
    Press 'Save setup...'; ChooseFile 'Save' $setupFile
    "Save: $(Status)"
    Start-Sleep -Seconds 2

    Say 'Change a setting, then load the file. The app lists what will change and asks first.'
    WriteSetting 'Current limit' '15'
    Start-Sleep -Seconds 1
    Press 'Load setup...'; ChooseFile 'Open' $setupFile
    $dialog = WaitForDialog 'Apply this setup'
    [System.Threading.Interlocked]::Exchange([ref][DemoRecorder]::Overlay, [long]$dialog) | Out-Null
    Start-Sleep -Seconds 4
    [DemoRecorder]::SaveShot($dialog, (Join-Path $images '07-setup-confirm.png'))
    [System.Threading.Interlocked]::Exchange([ref][DemoRecorder]::Overlay, [long]0) | Out-Null
    if (-not [DemoRecorder]::ClickId($dialog, 6)) { throw 'Yes button not found' }
    Start-Sleep -Seconds 3
    "Load: $(Status)"

    Say 'The History tab: every fault and setup is kept in a local SQLite database. The optional read-only local API serves it too.'
    SelectTab 'History'
    Press 'Start API'
    Start-Sleep -Seconds 2
    "API /api/faults/summary: $(Invoke-RestMethod 'http://127.0.0.1:5780/api/faults/summary' -TimeoutSec 5 | ConvertTo-Json -Depth 4 -Compress)"
    Start-Sleep -Seconds 4
    Shot '08-history.png'
    Press 'Stop API'

    Say 'A second plugin: the simulated SR-8 remote I/O module. Adding it changed nothing in the main app.'
    Press 'Disconnect'; Start-Sleep -Milliseconds 500
    PickFrom 'DeviceBox' 'SR-8'
    SetById 'PortBox' '1503'
    Press 'Connect'; Start-Sleep -Seconds 2
    "SR-8: $(Status)"
    SelectTab 'I/O panel'
    Start-Sleep -Seconds 2

    Say 'Switch on Output 1: Input 2 follows it. Switch on Output 2: Analog 2 rises, and Input 4 comes on above 5 V.'
    Toggle 'Output 1'
    Start-Sleep -Seconds 1
    Toggle 'Output 2'
    Start-Sleep -Seconds 8
    Shot '09-io-panel.png'

    Say "Disconnect, wait, reconnect: the module's watchdog has switched every output off by itself."
    Press 'Disconnect'; Start-Sleep -Seconds 4
    Press 'Connect'; Start-Sleep -Seconds 4
    Shot '10-io-watchdog.png'
    Press 'Reset watchdog'; Start-Sleep -Seconds 1
    Press 'Disconnect'; Start-Sleep -Milliseconds 500

    Say 'The offline helper answers from the device manual, on this PC. Asking the AI model takes about 10 to 20 seconds: shown at real speed.'
    SelectTab 'Settings'
    PickFrom 'DeviceBox' 'SD-100'
    SetById 'PortBox' '1502'
    SelectTab 'Helper'
    Ask 'How do I fix F004?'
    Say 'An answer, with the page it came from, and the manual text underneath so it can be checked.' 5
    Shot '11-helper-answer.png'

    Say 'A fault code the manual never mentions is refused by plain code, before any AI runs.'
    Ask 'What does fault F099 mean?'
    Start-Sleep -Seconds 4
    Shot '12-helper-refused-code.png'

    Say 'A subject the manual does not cover is refused too.'
    Ask 'What is the warranty period?'
    Start-Sleep -Seconds 4

    Say 'The search cannot rule this one out, so it reaches the AI model, which says the manual does not cover it.'
    Ask 'Which cable should I use for the motor?'
    Start-Sleep -Seconds 4
    Shot '13-helper-refused-model.png'

    Say 'A personal learning project. Simulated devices only: DriveMate has never been tested on real hardware.' 5

    [DemoRecorder]::Stop()
    'Recording finished.'
    Stop-Process -Id $app.Id -Force

    $mp4 = Join-Path $demo 'drivemate-demo.mp4'
    $gif = Join-Path $demo 'drivemate-demo.gif'
    Push-Location $frames
    & ffmpeg -y -hide_banner -loglevel error -f concat -i frames.ffconcat -vf 'fps=10,scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p' -c:v libx264 -crf 24 -movflags +faststart $mp4
    if ($LASTEXITCODE -ne 0) { throw 'Making the MP4 failed.' }
    & ffmpeg -y -hide_banner -loglevel error -f concat -i frames.ffconcat -vf 'fps=4,scale=900:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=64:stats_mode=diff[p];[b][p]paletteuse=dither=none' $gif
    if ($LASTEXITCODE -ne 0) { throw 'Making the GIF failed.' }
    Pop-Location
    Get-ChildItem $demo, $images -File | ForEach-Object { '{0,-34} {1,8:N0} KB' -f $_.Name, ($_.Length / 1KB) }
}
finally {
    if ([DemoRecorder]::Overlay -ne 0) { [DemoRecorder]::Overlay = 0 }
    Get-Process DriveMate.App, DriveMate.Simulator -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
    RemoveDemoFolder
    "Model still installed: $(Test-Path (Join-Path $realModels $modelName))"
}
