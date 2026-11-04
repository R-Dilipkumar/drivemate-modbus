using System.Windows;
using DriveMate.App.ViewModels;

namespace DriveMate.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var viewModel = new MainViewModel();
        DataContext = viewModel; // Every {Binding ...} in the XAML reads from this object.
        Closed += (_, _) => viewModel.Dispose();
    }
}
