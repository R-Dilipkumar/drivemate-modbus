using System.IO;
using System.Windows;
using System.Windows.Controls;
using DriveMate.App.ViewModels;
using DriveMate.Core;

namespace DriveMate.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        // Keep the whole window on small screens. Errors appear on its bottom line.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        string pluginsFolder = Path.Combine(AppContext.BaseDirectory, "plugins");
        _viewModel = new MainViewModel(PluginLoader.LoadFrom(pluginsFolder), new WpfDialogs(this));
        DataContext = _viewModel; // Every {Binding ...} in the XAML reads from this object.

        // The graph follows the data, not the mouse.
        LivePlot.UserInputProcessor.Disable();

        _viewModel.GraphDataChanged += (_, _) => DrawGraph();
        Closed += (_, _) => _viewModel.Dispose();
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == sender)
        {
            DrawGraph();
        }
    }

    /// <summary>
    /// The graph library draws through method calls instead of binding, so this one job lives
    /// in the window rather than the view model. It only draws while its tab is showing.
    /// </summary>
    private void DrawGraph()
    {
        if (!GraphTab.IsSelected)
        {
            return;
        }

        (double[] secondsAgo, double[] values) = _viewModel.GetGraphSeries();

        LivePlot.Plot.Clear();
        if (secondsAgo.Length > 0)
        {
            LivePlot.Plot.Add.ScatterLine(secondsAgo, values);
        }

        LivePlot.Plot.XLabel("Seconds ago");
        LivePlot.Plot.YLabel(_viewModel.GraphAxisLabel);
        LivePlot.Plot.Axes.SetLimitsX(-60, 0);
        LivePlot.Plot.Axes.AutoScaleY();
        LivePlot.Refresh();
    }
}
