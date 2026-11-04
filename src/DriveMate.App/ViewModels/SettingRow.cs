using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriveMate.Connection;
using DriveMate.Contracts;

namespace DriveMate.App.ViewModels;

/// <summary>One device setting on screen: its current value, a box for a new value, and a Write button.</summary>
public sealed partial class SettingRow(
    ParameterDefinition definition,
    ParameterService parameters,
    Action<DeviceCommunicationException> onCommunicationFailed) : ObservableObject
{
    [ObservableProperty]
    private string _currentText = "-";

    [ObservableProperty]
    private string _newValueText = "";

    [ObservableProperty]
    private string _message = "";

    [ObservableProperty]
    private bool _messageIsError;

    public ParameterDefinition Definition { get; } = definition;

    public string Name => Definition.Name;

    public string RangeText => $"{ValueText.Format(Definition.Min)} to {ValueText.Format(Definition.Max)} {Definition.Unit}".TrimEnd();

    public string Description => Definition.Description;

    public void ShowValue(double value)
    {
        string text = ValueText.Format(value);

        // If the device changed the value itself (a fault clears Enable), an old "confirmed" is now wrong.
        if (text != CurrentText && !MessageIsError)
        {
            Message = "";
        }

        CurrentText = text;
    }

    [RelayCommand]
    private async Task WriteAsync()
    {
        if (!ValueText.TryParse(NewValueText, out double value))
        {
            ShowResult($"\"{NewValueText}\" isn't a number.", isError: true);
            return;
        }

        try
        {
            double readBack = await parameters.WriteAsync(Definition, value);
            ShowValue(readBack);
            NewValueText = "";
            ShowResult(
                Definition.IsCommand
                    ? "Command sent."
                    : $"Written and confirmed: {ValueText.Format(readBack)} {Definition.Unit}".TrimEnd(),
                isError: false);
        }
        catch (ParameterRejectedException ex)
        {
            ShowResult(ex.Message, isError: true);
        }
        catch (WriteVerificationException ex)
        {
            ShowResult(ex.Message, isError: true);
        }
        catch (DeviceCommunicationException ex)
        {
            ShowResult(ex.Message, isError: true);
            onCommunicationFailed(ex);
        }
    }

    private void ShowResult(string message, bool isError)
    {
        Message = message;
        MessageIsError = isError;
    }
}
