using DriveMate.Assistant;

namespace DriveMate.Tests;

public sealed class ManualHelperTests
{
    private static readonly IReadOnlyList<ManualPassage> Passages =
    [
        new(7, "Fault F004: Overcurrent", "Meaning: current went above the limit of 10 A.", 1),
        new(7, "Fault F004: Overcurrent", "How to fix it: make Acceleration time longer.", 1),
        new(4, "Settings", "Acceleration time has a default of 500 ms.", 2),
    ];

    [Fact]
    public async Task A_question_the_manual_does_not_cover_never_reaches_the_model()
    {
        var model = new FakeModel("It means overheating.");
        HelperAnswer answer = await Ask("What does fault F099 mean?", model);

        Assert.Equal(HelperOutcome.NotCovered, answer.Outcome);
        Assert.Contains("F099", answer.Text, StringComparison.Ordinal);
        Assert.Empty(answer.Sources);
        Assert.Equal(0, model.CallCount);
    }

    [Fact]
    public async Task A_question_with_mostly_unknown_words_never_reaches_the_model()
    {
        var model = new FakeModel("Three years.");
        HelperAnswer answer = await Ask("What is the warranty period for firmware updates?", model);

        Assert.Equal(HelperOutcome.NotCovered, answer.Outcome);
        Assert.Equal(0, model.CallCount);
    }

    [Fact]
    public async Task Without_a_model_it_shows_the_closest_passages_and_no_made_up_answer()
    {
        HelperAnswer answer = await Ask("How do I fix F004?", model: null);

        Assert.Equal(HelperOutcome.PassagesOnly, answer.Outcome);
        Assert.Equal(7, answer.Sources[0].Page);
    }

    [Fact]
    public async Task A_good_answer_comes_with_pages_from_the_pdf()
    {
        var model = new FakeModel("Make Acceleration time longer.");
        HelperAnswer answer = await Ask("How do I fix F004?", model);

        Assert.Equal(HelperOutcome.Answered, answer.Outcome);
        Assert.Equal("Make Acceleration time longer.", answer.Text);
        Assert.Equal(7, Assert.Single(answer.Sources).Page);
    }

    [Fact]
    public async Task The_model_can_say_the_text_does_not_answer_the_question()
    {
        var model = new FakeModel("NOT_COVERED");
        HelperAnswer answer = await Ask("How do I fix F004?", model);

        Assert.Equal(HelperOutcome.NotCovered, answer.Outcome);
        Assert.Empty(answer.Sources);
    }

    [Fact]
    public async Task An_answer_with_a_number_not_in_the_manual_is_dropped()
    {
        var model = new FakeModel("Set the limit to 42 A.");
        HelperAnswer answer = await Ask("How do I fix F004?", model);

        Assert.Equal(HelperOutcome.PassagesOnly, answer.Outcome);
        Assert.Contains("42", answer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_with_a_code_not_in_the_manual_is_dropped()
    {
        var model = new FakeModel("This is the same as F005.");
        HelperAnswer answer = await Ask("How do I fix F004?", model);

        Assert.Equal(HelperOutcome.PassagesOnly, answer.Outcome);
    }

    [Theory]
    [InlineData("The limit is 10 A.")]
    [InlineData("1. Make Acceleration time longer.\n2. Check the limit of 10 A.")]
    [InlineData("The limit is 10.")]
    public async Task Numbers_from_the_text_and_list_numbers_are_allowed(string reply)
    {
        HelperAnswer answer = await Ask("How do I fix F004?", new FakeModel(reply));

        Assert.Equal(HelperOutcome.Answered, answer.Outcome);
    }

    [Fact]
    public async Task A_number_the_user_asked_about_may_appear_in_the_answer()
    {
        HelperAnswer answer = await Ask("How do I fix F004 at 77 A?", new FakeModel("Because 77 A is above the limit."));

        Assert.Equal(HelperOutcome.Answered, answer.Outcome);
    }

    [Fact]
    public async Task Pages_are_worked_out_from_the_words_the_answer_shares_with_the_manual()
    {
        HelperAnswer answer = await Ask("How do I fix F004 and what is the default acceleration time?", new FakeModel("The default is 500 ms."));

        Assert.Equal(HelperOutcome.Answered, answer.Outcome);
        Assert.Equal(4, answer.Sources[0].Page);
    }

    [Fact]
    public async Task A_model_can_not_put_a_made_up_page_on_screen()
    {
        HelperAnswer answer = await Ask("How do I fix F004?", new FakeModel("Make Acceleration time longer, as on page 99."));

        Assert.Equal(HelperOutcome.PassagesOnly, answer.Outcome);
        Assert.DoesNotContain(answer.Sources, s => s.Page == 99);
    }

    [Fact]
    public async Task An_empty_answer_falls_back_to_the_closest_passages()
    {
        HelperAnswer answer = await Ask("How do I fix F004?", new FakeModel("  \n "));

        Assert.Equal(HelperOutcome.PassagesOnly, answer.Outcome);
    }

    [Fact]
    public async Task A_model_failure_falls_back_to_the_closest_passages()
    {
        var model = new FakeModel(new ModelFailedException("out of memory"));
        HelperAnswer answer = await Ask("How do I fix F004?", model);

        Assert.Equal(HelperOutcome.PassagesOnly, answer.Outcome);
        Assert.Contains("out of memory", answer.Text, StringComparison.Ordinal);
        Assert.NotEmpty(answer.Sources);
    }

    [Fact]
    public async Task Stopping_returns_at_once_even_if_the_model_can_not_stop_yet()
    {
        using var index = new ManualIndex(Passages);
        var neverFinishes = new TaskCompletionSource<string>();
        var helper = new ManualHelper(index, new ModelThatIgnoresStop(neverFinishes.Task));
        using var stop = new CancellationTokenSource();

        Task asking = helper.AskAsync("How do I fix F004?", stop.Token);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_model_is_given_whole_sections_with_no_page_numbers_to_repeat()
    {
        string instructions = ManualHelper.BuildInstructions([Passages.Take(2).ToList()]);

        Assert.Contains("Meaning: current went above", instructions, StringComparison.Ordinal);
        Assert.Contains("How to fix it", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("page", instructions, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<HelperAnswer> Ask(string question, IAnswerModel? model)
    {
        using var index = new ManualIndex(Passages);
        return await new ManualHelper(index, model).AskAsync(question, TestContext.Current.CancellationToken);
    }

    private sealed class ModelThatIgnoresStop(Task<string> reply) : IAnswerModel
    {
        public Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken) => reply;
    }

    private sealed class FakeModel : IAnswerModel
    {
        private readonly string? _reply;
        private readonly Exception? _failure;

        public FakeModel(string reply) => _reply = reply;

        public FakeModel(Exception failure) => _failure = failure;

        public int CallCount { get; private set; }

        public Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken)
        {
            CallCount++;
            return _failure is null ? Task.FromResult(_reply!) : Task.FromException<string>(_failure);
        }
    }
}
