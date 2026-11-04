using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DriveMate.Contracts;

namespace DriveMate.Plugins.ServoDrive;

/// <summary>
/// The servo drive's own screen. It only sees the main app through IDeviceSession,
/// so it never touches the connection directly.
/// </summary>
public partial class ServoScreen : UserControl
{
    private static readonly Brush DisabledBrush = FrozenBrush(0x5A, 0x64, 0x70);
    private static readonly Brush RunningBrush = FrozenBrush(0x1B, 0x6E, 0x3C);
    private static readonly Brush FaultBrush = FrozenBrush(0xB3, 0x26, 0x1E);

    private readonly IDeviceSession _session;

    /// <summary>A static brush is shared by every screen, so it must be frozen (read-only) to be safe on any thread.</summary>
    private static Brush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    public ServoScreen(IDeviceSession session)
    {
        InitializeComponent();
        _session = session;
        _session.SnapshotChanged += OnSnapshotChanged;
    }

    private void OnSnapshotChanged(object? sender, DeviceSnapshot snapshot)
    {
        if (!snapshot.IsConnected)
        {
            ShowNotConnected();
            return;
        }

        int status = (int)Value(snapshot, ServoParameters.Status);
        double speedRpm = Value(snapshot, ServoParameters.ActualSpeed);

        StateText.Text = ServoParameters.Status.ValueLabels!.GetValueOrDefault(status, $"Unknown status {status}").ToUpperInvariant();
        StateBadge.Background = status switch
        {
            ServoParameters.StatusRunning => RunningBrush,
            ServoParameters.StatusFault => FaultBrush,
            _ => DisabledBrush,
        };

        SpeedBar.Value = Math.Abs(speedRpm);
        SpeedText.Text = $"{speedRpm:0} rpm";
        CurrentText.Text = $"{Value(snapshot, ServoParameters.MotorCurrent):0.0} A";
        TemperatureText.Text = $"{Value(snapshot, ServoParameters.DriveTemperature):0.0} °C";

        ShowFault((int)Value(snapshot, ServoParameters.ActiveFault));

        StartButton.IsEnabled = status == ServoParameters.StatusDisabled;
        StopButton.IsEnabled = status == ServoParameters.StatusRunning;
        ResetButton.IsEnabled = status == ServoParameters.StatusFault;
    }

    private static double Value(DeviceSnapshot snapshot, ParameterDefinition parameter) =>
        snapshot.Values[parameter.Id];

    private void ShowFault(int faultCode)
    {
        if (faultCode == 0)
        {
            FaultPanel.Visibility = Visibility.Collapsed;
            return;
        }

        FaultPanel.Visibility = Visibility.Visible;
        FaultTitle.Text = ServoParameters.ActiveFault.ValueLabels!.GetValueOrDefault(faultCode, $"Unknown fault {faultCode}");
        FaultAdvice.Text = faultCode switch
        {
            2 => "The drive got too hot. Let it cool and reduce the load, then reset the fault.",
            4 => "Motor current went above the Current limit setting. Lengthen the acceleration time or raise the limit, then reset the fault.",
            _ => "No advice is available for this fault.",
        };
    }

    private void ShowNotConnected()
    {
        StateText.Text = "NOT CONNECTED";
        StateBadge.Background = DisabledBrush;
        SpeedBar.Value = 0;
        SpeedText.Text = "-";
        CurrentText.Text = "-";
        TemperatureText.Text = "-";
        FaultPanel.Visibility = Visibility.Collapsed;
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        ResetButton.IsEnabled = false;
    }

    private async void OnStartClick(object sender, RoutedEventArgs e) => await WriteAsync(ServoParameters.Enable, 1);

    private async void OnStopClick(object sender, RoutedEventArgs e) => await WriteAsync(ServoParameters.Enable, 0);

    private async void OnResetClick(object sender, RoutedEventArgs e) => await WriteAsync(ServoParameters.FaultReset, 1);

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
