using System.IO;
using System.Windows;
using System.Windows.Controls;
using DriveMate.App.ViewModels;
using DriveMate.Core;
using DriveMate.Data;

namespace DriveMate.App;

public partial class MainWindow : Window
{
    private const string DataFolderVariable = "DRIVEMATE_DATA_FOLDER";

    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        // Keep the whole window on small screens. Errors appear on its bottom line.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        string pluginsFolder = Path.Combine(AppContext.BaseDirectory, "plugins");
        (IHistoryStore? history, string? historyProblem) = OpenHistory();
        _viewModel = new MainViewModel(PluginLoader.LoadFrom(pluginsFolder), new WpfDialogs(this), history, historyProblem);
        DataContext = _viewModel; // Every {Binding ...} in the XAML reads from this object.

        HistoryLocationText.Text = history is SqliteHistoryStore store
            ? $"Stored on this PC in {store.DatabasePath}"
            : "History isn't available this time.";

        // The graph follows the data, not the mouse.
        LivePlot.UserInputProcessor.Disable();

        _viewModel.GraphDataChanged += (_, _) => DrawGraph();
        Closed += (_, _) => _viewModel.Dispose();
    }

    /// <summary>A damaged database shouldn't stop someone working with a device, so the app starts without it.</summary>
    private static (IHistoryStore? History, string? Problem) OpenHistory()
    {
        // Tests point this somewhere else, so they don't mix with real history.
        string folder = Environment.GetEnvironmentVariable(DataFolderVariable)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveMate");

        try
        {
            return (new SqliteHistoryStore(Path.Combine(folder, "history.db")), null);
        }
        catch (HistoryException ex)
        {
            return (null, ex.Message);
        }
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
