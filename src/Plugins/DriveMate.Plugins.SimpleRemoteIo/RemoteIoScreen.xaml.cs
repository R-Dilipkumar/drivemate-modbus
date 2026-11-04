using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using DriveMate.Contracts;

namespace DriveMate.Plugins.SimpleRemoteIo;

/// <summary>
/// The module's own screen: lamps for inputs, switches for outputs, and bars for analog values.
/// It only sees the main app through IDeviceSession.
/// </summary>
public partial class RemoteIoScreen : UserControl
{
    private static readonly Brush OkBrush = FrozenBrush(0x1B, 0x6E, 0x3C);
    private static readonly Brush TrippedBrush = FrozenBrush(0xB3, 0x26, 0x1E);
    private static readonly Brush UnknownBrush = FrozenBrush(0x5A, 0x64, 0x70);
    private static readonly Brush LampOnBrush = FrozenBrush(0x1B, 0x9E, 0x4B);
    private static readonly Brush LampOffBrush = FrozenBrush(0xD5, 0xDA, 0xE0);

    private readonly IDeviceSession _session;
    private readonly Ellipse[] _inputLamps;
    private readonly TextBlock[] _inputTexts;
    private readonly ToggleButton[] _outputButtons;

    // True while this code is setting the switches to match the device, so that isn't taken as a person's choice.
    private bool _showingDeviceState;

    public RemoteIoScreen(IDeviceSession session)
    {
        InitializeComponent();
        _session = session;
        _inputLamps = [InputLamp1, InputLamp2, InputLamp3, InputLamp4];
        _inputTexts = [InputText1, InputText2, InputText3, InputText4];
        _outputButtons = [OutputButton1, OutputButton2, OutputButton3, OutputButton4];
        _session.SnapshotChanged += OnSnapshotChanged;
    }

    /// <summary>A static brush is shared by every screen, so it must be frozen (read-only) to be safe on any thread.</summary>
    private static Brush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private void OnSnapshotChanged(object? sender, DeviceSnapshot snapshot)
    {
        if (!snapshot.IsConnected)
        {
            ShowNotConnected();
            return;
        }

        int status = (int)snapshot.Values[RemoteIoParameters.Status.Id];
        bool tripped = status != RemoteIoParameters.StatusOk;

        StateText.Text = RemoteIoParameters.Status.ValueLabels!.GetValueOrDefault(status, $"Unknown status {status}").ToUpperInvariant();
        StateBadge.Background = tripped ? TrippedBrush : OkBrush;
        WatchdogPanel.Visibility = tripped ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < _inputLamps.Length; i++)
        {
            bool on = snapshot.Values[RemoteIoParameters.Inputs[i].Id] != 0;
            _inputLamps[i].Fill = on ? LampOnBrush : LampOffBrush;

            // The word matters too: colour alone doesn't work for everyone.
            _inputTexts[i].Text = $"Input {i + 1}: {(on ? "On" : "Off")}";
        }

        _showingDeviceState = true;
        for (int i = 0; i < _outputButtons.Length; i++)
        {
            _outputButtons[i].IsEnabled = !tripped;
            _outputButtons[i].IsChecked = snapshot.Values[RemoteIoParameters.Outputs[i].Id] != 0;
        }

        _showingDeviceState = false;

        ShowAnalog(Analog1Bar, Analog1Text, snapshot.Values[RemoteIoParameters.Analog1.Id]);
        ShowAnalog(Analog2Bar, Analog2Text, snapshot.Values[RemoteIoParameters.Analog2.Id]);
    }

    private static void ShowAnalog(ProgressBar bar, TextBlock text, double volts)
    {
        bar.Value = volts;
        text.Text = $"{volts:0.00} V";
    }

    private void ShowNotConnected()
    {
        StateText.Text = "NOT CONNECTED";
        StateBadge.Background = UnknownBrush;
        WatchdogPanel.Visibility = Visibility.Collapsed;

        for (int i = 0; i < _inputLamps.Length; i++)
        {
            _inputLamps[i].Fill = LampOffBrush;
            _inputTexts[i].Text = $"Input {i + 1}: -";
        }

        _showingDeviceState = true;
        foreach (ToggleButton button in _outputButtons)
        {
            button.IsEnabled = false;
            button.IsChecked = false;
        }

        _showingDeviceState = false;

        Analog1Bar.Value = 0;
        Analog2Bar.Value = 0;
        Analog1Text.Text = "-";
        Analog2Text.Text = "-";
    }

    /// <summary>
    /// Uses Checked and Unchecked rather than Click, because accessibility tools can change a switch
    /// without raising Click. Those events also fire when code changes the switch, hence the guard.
    /// </summary>
    private async void OnOutputChanged(object sender, RoutedEventArgs e)
    {
        if (_showingDeviceState)
        {
            return;
        }

        var button = (ToggleButton)sender;
        int index = Array.IndexOf(_outputButtons, button);
        await WriteAsync(RemoteIoParameters.Outputs[index], button.IsChecked == true ? 1 : 0);
    }

    private async void OnResetClick(object sender, RoutedEventArgs e) => await WriteAsync(RemoteIoParameters.WatchdogReset, 1);

    private async Task WriteAsync(ParameterDefinition parameter, double value)
    {
        ActionError.Text = "";
        try
        {
            await _session.WriteAsync(parameter, value);
        }
        catch (Exception ex) when (ex is DeviceCommunicationException or WriteVerificationException or ParameterRejectedException)
        {
            ActionError.Text = ex.Message;
        }
    }
}
