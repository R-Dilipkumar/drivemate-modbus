using System.Text.Json;
using DriveMate.Assistant;

// Measures the helper's search against a list of questions with known answers, and prints what it
// finds. Run it from the repo root:
//   dotnet run --project tools/DriveMate.HelperEval -- tests/DriveMate.Tests/HelperQuestions/tuning.json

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

foreach (ManualIndex index in indexes.Values)
{
    index.Dispose();
}

internal sealed record EvalQuestion(string Manual, string Question, int[] Pages);

internal sealed record EvalResult(EvalQuestion Question, SearchResult Search)
{
    public bool FoundRightPage => Search.Passages.Any(p => Question.Pages.Contains(p.Page));

    public bool Passes(double limit) => Search.MissingExactTerm is null && Search.Coverage >= limit;
}
