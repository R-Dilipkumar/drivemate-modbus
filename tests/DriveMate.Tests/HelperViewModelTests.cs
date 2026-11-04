using DriveMate.App.ViewModels;
using DriveMate.Assistant;
using DriveMate.Contracts;

namespace DriveMate.Tests;

public sealed class HelperViewModelTests
{
    [Fact]
    public async Task Without_a_model_it_shows_pages_from_the_selected_devices_manual()
    {
        using var helper = new HelperViewModel(new FakeModelSource());
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "How do I fix F004?";
        await helper.AskCommand.ExecuteAsync(null);

        Assert.Contains("No AI answer", helper.OutcomeText, StringComparison.Ordinal);
        Assert.StartsWith("Page 7:", helper.Sources[0].Location, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_question_is_answered_from_the_manual_of_the_device_picked_now()
    {
        using var helper = new HelperViewModel(new FakeModelSource());
        helper.UseManualOf(TestPlugins.Servo);
        helper.UseManualOf(TestPlugins.RemoteIo);

        helper.Question = "How do I reset the watchdog?";
        await helper.AskCommand.ExecuteAsync(null);

        Assert.Contains(helper.Sources, s => s.Location.StartsWith("Page 5:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_code_not_in_the_manual_is_refused_and_shows_no_pages()
    {
        using var helper = new HelperViewModel(new FakeModelSource());
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "What does F099 mean?";
        await helper.AskCommand.ExecuteAsync(null);

        Assert.Contains("Not covered", helper.OutcomeText, StringComparison.Ordinal);
        Assert.Empty(helper.Sources);
    }

    [Fact]
    public async Task A_checked_ai_answer_appears_with_its_page()
    {
        var source = new FakeModelSource(new FakeModel("Make Acceleration time longer."));
        using var helper = new HelperViewModel(source);
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "How do I fix F004?";
        await helper.AskCommand.ExecuteAsync(null);

        Assert.Equal("Make Acceleration time longer.", helper.AnswerText);
        Assert.StartsWith("Page 7:", helper.Sources[0].Location, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_that_will_not_load_still_leaves_search_working()
    {
        var source = new FakeModelSource(new ModelFailedException("the file is damaged"));
        using var helper = new HelperViewModel(source);
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "How do I fix F004?";
        await helper.AskCommand.ExecuteAsync(null);

        Assert.Contains("the file is damaged", helper.OutcomeText, StringComparison.Ordinal);
        Assert.NotEmpty(helper.Sources);
    }

    [Fact]
    public async Task Stop_cancels_a_question_that_is_running()
    {
        using var helper = new HelperViewModel(new FakeModelSource(new FakeModel(waitForCancel: true)));
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "How do I fix F004?";
        Task asking = helper.AskCommand.ExecuteAsync(null);
        helper.AskCancelCommand.Execute(null);
        await asking;

        Assert.Equal("Stopped.", helper.OutcomeText);
        Assert.Empty(helper.Sources);
    }

    [Fact]
    public async Task Picking_another_device_while_asking_never_shows_the_old_devices_answer()
    {
        using var helper = new HelperViewModel(new FakeModelSource(new FakeModel(waitForCancel: true)));
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "How do I fix F004?";
        Task asking = helper.AskCommand.ExecuteAsync(null);
        helper.UseManualOf(TestPlugins.RemoteIo);
        await asking;

        Assert.Empty(helper.Sources);
        Assert.Equal("", helper.AnswerText);
        Assert.True(helper.HasManual);
    }

    [Fact]
    public void A_device_with_no_manual_says_so_and_can_not_be_asked()
    {
        using var helper = new HelperViewModel(new FakeModelSource());

        helper.UseManualOf(new PluginWithManual(null));
        helper.Question = "How do I fix F004?";

        Assert.Contains("no manual", helper.ManualStatus, StringComparison.Ordinal);
        Assert.False(helper.AskCommand.CanExecute(null));
    }

    [Fact]
    public void A_missing_manual_file_is_explained_and_can_not_be_asked()
    {
        using var helper = new HelperViewModel(new FakeModelSource());

        helper.UseManualOf(new PluginWithManual(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pdf")));
        helper.Question = "How do I fix F004?";

        Assert.Contains("not found", helper.ManualStatus, StringComparison.Ordinal);
        Assert.False(helper.AskCommand.CanExecute(null));
    }

    [Fact]
    public void An_empty_question_can_not_be_asked()
    {
        using var helper = new HelperViewModel(new FakeModelSource());
        helper.UseManualOf(TestPlugins.Servo);

        helper.Question = "   ";

        Assert.False(helper.AskCommand.CanExecute(null));
    }

    private sealed class FakeModelSource : IAnswerModelSource
    {
        private readonly IAnswerModel? _model;
        private readonly Exception? _failure;

        public FakeModelSource()
        {
        }

        public FakeModelSource(IAnswerModel model) => _model = model;

        public FakeModelSource(Exception failure) => _failure = failure;

        public string Description => "Fake model.";

        public Task<IAnswerModel?> GetModelAsync(CancellationToken cancellationToken) =>
            _failure is null ? Task.FromResult(_model) : Task.FromException<IAnswerModel?>(_failure);
    }

    private sealed class FakeModel : IAnswerModel
    {
        private readonly string _reply;
        private readonly bool _waitForCancel;

        public FakeModel(string reply = "", bool waitForCancel = false)
        {
            _reply = reply;
            _waitForCancel = waitForCancel;
        }

        public async Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken)
        {
            if (_waitForCancel)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return _reply;
        }
    }

    private sealed class PluginWithManual : IDevicePlugin
    {
        public PluginWithManual(string? manualPath) => ManualPath = manualPath;

        public string DeviceTypeId => "test.plugin";

        public string DisplayName => "Test device";

        public IReadOnlyList<ParameterDefinition> Settings => [];

        public IReadOnlyList<ParameterDefinition> LiveValues => [];

        public string ScreenTitle => "Test";

        public string? ManualPath { get; }

        public object CreateScreen(IDeviceSession session) => new object();

        public string? WhyNotSafeToApplySetup(IReadOnlyDictionary<string, double> latestValues) => null;
    }
}
