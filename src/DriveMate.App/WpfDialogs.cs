using System.Windows;
using DriveMate.App.ViewModels;
using Microsoft.Win32;

namespace DriveMate.App;

internal sealed class WpfDialogs(Window owner) : IUserDialogs
{
    private const string SetupFileFilter = "DriveMate setup (*.json)|*.json";

    public string? PickSetupFileToSave(string suggestedName)
    {
        var dialog = new SaveFileDialog { Filter = SetupFileFilter, FileName = suggestedName, DefaultExt = ".json" };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? PickSetupFileToOpen()
    {
        var dialog = new OpenFileDialog { Filter = SetupFileFilter };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public bool Confirm(string title, string message) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
