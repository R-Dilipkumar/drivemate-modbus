using System.Diagnostics;
using System.Text.Json;
using DriveMate.Assistant;
using DriveMate.Assistant.Llm;

// Measures the helper against questions with known answers. Run it from the repo root.
//   Search only:   dotnet run --project tools/DriveMate.HelperEval -- <questions.json>
//   With a model:  dotnet run --project tools/DriveMate.HelperEval -- <questions.json> <model.gguf>

const int PassagesShown = 3;

Dictionary<string, string> manualPaths = new()
{
    ["sd100"] = "src/Plugins/DriveMate.Plugins.ServoDrive/manual.pdf",
    ["sr8"] = "src/Plugins/DriveMate.Plugins.SimpleRemoteIo/manual.pdf",
};

List<EvalQuestion> questions = JsonSerializer.Deserialize<List<EvalQuestion>>(
    File.ReadAllText(args[0]),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

Dictionary<string, ManualIndex> indexes = manualPaths.ToDictionary(
    pair => pair.Key,
    pair => new ManualIndex(ManualReader.Read(pair.Value)));

if (args.Length >= 2)
{
    await MeasureModelAsync(args[1]);
}
else
{
    MeasureSearch();
}

foreach (ManualIndex index in indexes.Values)
{
    index.Dispose();
}

return;

void MeasureSearch()
{
    List<EvalResult> results = questions
        .Select(q => new EvalResult(q, indexes[q.Manual].Search(q.Question, PassagesShown)))
        .ToList();

    List<EvalResult> answerable = results.Where(r => r.Question.Pages.Length > 0).ToList();
    List<EvalResult> notCovered = results.Where(r => r.Question.Pages.Length == 0).ToList();

    Console.WriteLine($"{answerable.Count} answerable questions, {notCovered.Count} the manual doesn't cover.");
    Console.WriteLine();

    int found = answerable.Count(r => r.FoundRightPage);
    Console.WriteLine($"Right page in the top {PassagesShown}: {found} of {answerable.Count}");
    foreach (EvalResult r in answerable.Where(r => !r.FoundRightPage))
    {
        string pages = string.Join(",", r.Search.Passages.Select(p => p.Page));
        Console.WriteLine($"  MISSED [{r.Question.Manual}] {r.Question.Question} (wanted {string.Join(",", r.Question.Pages)}, got {pages})");
    }

    Console.WriteLine();
    Console.WriteLine("Limit  Wrongly refused  Wrongly let through");
    for (double limit = 0.3; limit < 0.96; limit += 0.05)
    {
        int refused = answerable.Count(r => !r.Passes(limit));
        int through = notCovered.Count(r => r.Passes(limit));
        Console.WriteLine($"{limit,5:0.00}  {refused,15}  {through,19}");
    }

    Console.WriteLine();
    Console.WriteLine("Coverage of each question (answerable lowest first, then not covered highest first):");
    foreach (EvalResult r in answerable.OrderBy(r => r.Search.Coverage))
    {
        Console.WriteLine($"  {r.Search.Coverage:0.00}  yes  {r.Question.Question}");
    }

    foreach (EvalResult r in notCovered.OrderByDescending(r => r.Search.Coverage))
    {
        string why = r.Search.MissingExactTerm is null ? "" : $"  [exact term missing: {r.Search.MissingExactTerm}]";
        Console.WriteLine($"  {r.Search.Coverage:0.00}  no   {r.Question.Question}{why}");
    }
}

async Task MeasureModelAsync(string modelPath)
{
    string expectedPath = Path.Combine(Path.GetDirectoryName(args[0])!, "expected-answers.json");
    Dictionary<string, string> expected = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(expectedPath))!;

    var loadTimer = Stopwatch.StartNew();
    // The library can't build Gemma 4's layout, so it's written out here from the model file's template.
    Func<string, string, string>? layout = Path.GetFileName(modelPath).StartsWith("gemma-4", StringComparison.OrdinalIgnoreCase)
        ? (instructions, question) => $"<|turn>system\n{instructions}<turn|>\n<|turn>user\n{question}<turn|>\n<|turn>model\n"
        : null;
    using LlamaAnswerModel loaded = await LlamaAnswerModel.LoadAsync(modelPath, CancellationToken.None, layout);
    var model = new RememberingModel(loaded);
    Console.WriteLine($"Model: {Path.GetFileName(modelPath)}, loaded in {loadTimer.Elapsed.TotalSeconds:0.0} s");
    Console.WriteLine();

    var modelTimes = new List<double>();
    int rightAnswer = 0, otherAnswer = 0, answerableRefused = 0, answerableDropped = 0;
    int rightlyRefused = 0, wronglyAnswered = 0, passagesOnly = 0, wrongPage = 0;

    foreach (EvalQuestion question in questions)
    {
        model.LastReply = null;
        var timer = Stopwatch.StartNew();
        HelperAnswer answer =await new ManualHelper(indexes[question.Manual], model).AskAsync(question.Question);
        timer.Stop();

        bool modelRan = timer.Elapsed.TotalSeconds > 0.5;
        if (modelRan)
        {
            modelTimes.Add(timer.Elapsed.TotalSeconds);
        }

        bool shouldAnswer = question.Pages.Length > 0;
        string verdict;
        if (shouldAnswer)
        {
            bool hasKey = expected[question.Question].Split('|')
                .Any(key => answer.Text.Contains(key, StringComparison.OrdinalIgnoreCase));
            bool rightPage = answer.Sources.Any(s => question.Pages.Contains(s.Page));
            switch (answer.Outcome)
            {
                case HelperOutcome.Answered when hasKey:
                    rightAnswer++;
                    verdict = rightPage ? "RIGHT" : "RIGHT, WRONG PAGE";
                    wrongPage += rightPage ? 0 : 1;
                    break;
                case HelperOutcome.Answered:
                    otherAnswer++;
                    verdict = "CHECK BY HAND";
                    break;
                case HelperOutcome.NotCovered:
                    answerableRefused++;
                    verdict = "WRONGLY REFUSED";
                    break;
                default:
                    answerableDropped++;
                    verdict = "DROPPED";
                    break;
            }
        }
        else
        {
            switch (answer.Outcome)
            {
                case HelperOutcome.NotCovered:
                    rightlyRefused++;
                    verdict = "RIGHTLY REFUSED";
                    break;
                case HelperOutcome.Answered:
                    wronglyAnswered++;
                    verdict = "ANSWERED, SHOULD REFUSE";
                    break;
                default:
                    passagesOnly++;
                    verdict = "NO ANSWER, SHOWED PASSAGES";
                    break;
            }
        }

        string pages = string.Join(",", answer.Sources.Select(s => s.Page));
        Console.WriteLine($"[{verdict}] {timer.Elapsed.TotalSeconds:0.0}s [{question.Manual}] {question.Question}");
        Console.WriteLine($"    pages {pages}: {answer.Text.ReplaceLineEndings(" ")}");
        if (answer.Outcome != HelperOutcome.Answered && model.LastReply is { } rawReply)
        {
            Console.WriteLine($"    the model said: {rawReply.ReplaceLineEndings(" ")}");
        }
    }

    Console.WriteLine();
    Console.WriteLine("Should be answered:");
    Console.WriteLine($"  Expected fact found: {rightAnswer} (of these, the right page wasn't shown for {wrongPage})");
    Console.WriteLine($"  Answered, fact not found (check by hand): {otherAnswer}");
    Console.WriteLine($"  Dropped by the number check, or model failed: {answerableDropped}");
    Console.WriteLine($"  Wrongly refused: {answerableRefused}");
    Console.WriteLine("Should be refused:");
    Console.WriteLine($"  Rightly refused: {rightlyRefused}");
    Console.WriteLine($"  Answered anyway: {wronglyAnswered}");
    Console.WriteLine($"  No answer, showed passages: {passagesOnly}");
    if (modelTimes.Count > 0)
    {
        modelTimes.Sort();
        Console.WriteLine($"Seconds per question the model ran on: median {modelTimes[modelTimes.Count / 2]:0.0}, slowest {modelTimes[^1]:0.0}, over {modelTimes.Count} questions");
    }

    Console.WriteLine($"Peak memory: {Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)} MB");
}

internal sealed class RememberingModel(IAnswerModel inner) : IAnswerModel
{
    public string? LastReply { get; set; }

    public async Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken)
    {
        LastReply = await inner.CompleteAsync(instructions, question, cancellationToken);
        return LastReply;
    }
}

internal sealed record EvalQuestion(string Manual, string Question, int[] Pages);

internal sealed record EvalResult(EvalQuestion Question, SearchResult Search)
{
    public bool FoundRightPage => Search.Passages.Any(p => Question.Pages.Contains(p.Page));

    public bool Passes(double limit) => Search.MissingExactTerm is null && Search.Coverage >= limit;
}
