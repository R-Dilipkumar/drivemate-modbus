using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriveMate.Assistant;
using DriveMate.Contracts;

namespace DriveMate.App.ViewModels;

/// <summary>One place in the manual. The page and text come straight from the PDF.</summary>
public sealed record HelperSourceRow(string Location, string Text);

/// <summary>The "ask the manual" screen. It works on the manual of whichever device type is selected.</summary>
public sealed partial class HelperViewModel : ObservableObject, IDisposable
{
    private readonly IAnswerModelSource _modelSource;
    private ManualIndex? _index;
    private ManualIndex? _indexToDisposeAfterAsking;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskCommand))]
    private string _question = "";

    [ObservableProperty]
    private string _answerText = "";

    [ObservableProperty]
    private string _outcomeText = "";

    [ObservableProperty]
    private string _manualStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskCommand))]
    private bool _hasManual;

    public HelperViewModel(IAnswerModelSource modelSource)
    {
        _modelSource = modelSource;
    }

    public ObservableCollection<HelperSourceRow> Sources { get; } = [];

    public string ModelDescription => _modelSource.Description;

    /// <summary>Switches to a device type's manual. Called whenever a different device type is picked.</summary>
    public void UseManualOf(IDevicePlugin? plugin)
    {
        AskCancelCommand.Execute(null);
        RetireIndex();
        HasManual = false;
        ClearAnswer();

        if (plugin?.ManualPath is not { } path)
        {
            ManualStatus = "This device type has no manual.";
            return;
        }

        try
        {
            IReadOnlyList<ManualPassage> passages = ManualReader.Read(path);
            _index = new ManualIndex(passages);
            HasManual = true;
            ManualStatus = $"Using the {plugin.DisplayName} manual, {passages.Max(p => p.Page)} pages.";
        }
        catch (ManualUnreadableException ex)
        {
            ManualStatus = ex.Message;
        }
    }

    private bool CanAsk() => HasManual && !string.IsNullOrWhiteSpace(Question);

    [RelayCommand(CanExecute = nameof(CanAsk), IncludeCancelCommand = true)]
    private async Task AskAsync(CancellationToken cancellationToken)
    {
        ManualIndex index = _index!;
        string question = Question;
        ClearAnswer();
        OutcomeText = "Working on it...";

        try
        {
            // Off the screen's thread, because the live values must keep updating while the model runs.
            (HelperAnswer answer, string? modelProblem) = await Task.Run(
                async () =>
                {
                    (IAnswerModel? model, string? problem) = await GetModelAsync(cancellationToken);
                    return (await new ManualHelper(index, model).AskAsync(question, cancellationToken), problem);
                },
                cancellationToken);

            if (ReferenceEquals(index, _index))
            {
                ShowAnswer(answer, modelProblem, index);
            }
        }
        catch (OperationCanceledException)
        {
            OutcomeText = "Stopped.";
        }
        finally
        {
            _indexToDisposeAfterAsking?.Dispose();
            _indexToDisposeAfterAsking = null;
        }
    }

    private async Task<(IAnswerModel? Model, string? Problem)> GetModelAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await _modelSource.GetModelAsync(cancellationToken), null);
        }
        catch (ModelFailedException ex)
        {
            return (null, ex.Message);
        }
    }

    private void ShowAnswer(HelperAnswer answer, string? modelProblem, ManualIndex index)
    {
        OutcomeText = answer.Outcome switch
        {
            HelperOutcome.Answered => "Answer from the manual. Check it against the pages below.",
            HelperOutcome.PassagesOnly => "No AI answer.",
            _ => "Not covered by this manual.",
        };
        if (modelProblem is not null)
        {
            OutcomeText += $" The AI model couldn't load: {modelProblem}";
        }

        AnswerText = answer.Text;
        foreach (ManualPassage source in answer.Sources)
        {
            string text = string.Join(" ", index.SectionOf(source).Select(p => p.Text));
            Sources.Add(new HelperSourceRow($"Page {source.Page}: {source.Heading}", text));
        }
    }

    private void ClearAnswer()
    {
        AnswerText = "";
        OutcomeText = "";
        Sources.Clear();
    }

    private void RetireIndex()
    {
        if (AskCommand.IsRunning)
        {
            // The question being cancelled may still be using it.
            _indexToDisposeAfterAsking = _index;
        }
        else
        {
            _index?.Dispose();
        }

        _index = null;
    }

    public void Dispose()
    {
        AskCancelCommand.Execute(null);
        RetireIndex();
    }
}
