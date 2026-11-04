using DriveMate.Assistant;
using DriveMate.Assistant.Llm;

namespace DriveMate.Tests;

public sealed class LocalModelTests
{
    private const string InstalledModelName = "Phi-4-mini-instruct-Q4_K_M.gguf";

    [Fact]
    public async Task No_model_file_is_a_normal_state_and_says_how_to_add_one()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gguf");
        var source = new LocalModelSource(path);

        Assert.Null(await source.GetModelAsync(TestContext.Current.CancellationToken));
        Assert.Contains("No AI model is installed", source.Description, StringComparison.Ordinal);
        Assert.Contains(path, source.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_damaged_model_file_gives_a_clear_error_and_no_crash()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gguf");
        await File.WriteAllTextAsync(path, "This is not a model.", TestContext.Current.CancellationToken);
        var source = new LocalModelSource(path);

        await Assert.ThrowsAsync<ModelFailedException>(() => source.GetModelAsync(TestContext.Current.CancellationToken));
        File.Delete(path);
    }

    // The model is too big to keep in the repo or download on every push, so this only runs where
    // build/get-model.ps1 has been run. Without it the test shows as skipped, never as passed.
    [Fact]
    public async Task The_real_model_answers_from_the_manual_and_refuses_what_is_not_there()
    {
        string modelPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveMate", "models", InstalledModelName);
        Assert.SkipUnless(File.Exists(modelPath), "The AI model isn't installed on this PC.");

        string manual = Path.Combine(TestPlugins.RepoRoot, "src", "Plugins", "DriveMate.Plugins.ServoDrive", "manual.pdf");
        using var index = new ManualIndex(ManualReader.Read(manual));
        using LlamaAnswerModel model = await LlamaAnswerModel.LoadAsync(modelPath, TestContext.Current.CancellationToken);
        var helper = new ManualHelper(index, model);

        HelperAnswer answered = await helper.AskAsync("What port does the SD-100 use in the simulator?", TestContext.Current.CancellationToken);
        Assert.Equal(HelperOutcome.Answered, answered.Outcome);
        Assert.Contains("1502", answered.Text, StringComparison.Ordinal);
        Assert.Contains(answered.Sources, s => s.Page == 3);

        // The search can't rule this one out, so the refusal has to come from the model itself.
        HelperAnswer refused = await helper.AskAsync("Which cable should I use for the motor?", TestContext.Current.CancellationToken);
        Assert.Equal(HelperOutcome.NotCovered, refused.Outcome);

        // Stop returns at once, and the next question still works once the stopped one has finished.
        using (var stop = new CancellationTokenSource())
        {
            Task stopped = helper.AskAsync("How do I fix F004?", stop.Token);
            await Task.Delay(500, TestContext.Current.CancellationToken);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }

        HelperAnswer afterStop = await helper.AskAsync("What port does the SD-100 use in the simulator?", TestContext.Current.CancellationToken);
        Assert.Equal(HelperOutcome.Answered, afterStop.Outcome);
        Assert.Contains("1502", afterStop.Text, StringComparison.Ordinal);
    }
}
