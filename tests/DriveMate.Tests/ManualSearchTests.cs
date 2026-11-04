using System.Text.Json;
using DriveMate.Assistant;

namespace DriveMate.Tests;

public sealed class ManualSearchTests
{
    private const int PassagesToCheck = 3;

    // Measured results are recorded in the README. These limits stop them quietly getting worse.
    private const double LowestRightPageShare = 0.9;
    private const double HighestWronglyRefusedShare = 0.1;
    private const double HighestWronglyLetThroughShare = 0.1;

    private static readonly IReadOnlyList<ManualPassage> Passages =
    [
        new(1, "Faults", "Fault F004 means too much current.", 1),
        new(1, "Faults", "Clear faults by setting Fault reset to 1.", 1),
        new(2, "Speed", "Acceleration time sets how fast the motor speeds up.", 2),
        new(3, "Network", "The device listens on port 1502.", 3),
    ];

    [Fact]
    public void Finds_a_word_in_another_form()
    {
        using var index = new ManualIndex(Passages);

        SearchResult result = index.Search("how do I clear a fault", PassagesToCheck);

        Assert.Equal(1, result.Passages[0].Page);
    }

    [Fact]
    public void A_code_the_manual_never_mentions_is_reported_and_nothing_is_returned()
    {
        using var index = new ManualIndex(Passages);

        SearchResult result = index.Search("What does fault F099 mean?", PassagesToCheck);

        Assert.Equal("F099", result.MissingExactTerm);
        Assert.Empty(result.Passages);
    }

    [Fact]
    public void A_similar_channel_number_does_not_count_as_a_match()
    {
        using var index = new ManualIndex(Passages);

        SearchResult result = index.Search("what is on port 9000", PassagesToCheck);

        Assert.Equal("port 9000", result.MissingExactTerm);
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("fault\" OR \"")]
    [InlineData("NEAR(fault speed)")]
    [InlineData("body:fault *")]
    [InlineData("'; DROP TABLE passages; --")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("what is the")]
    public void Odd_questions_never_cause_a_search_error(string question)
    {
        using var index = new ManualIndex(Passages);

        SearchResult result = index.Search(question, PassagesToCheck);

        Assert.NotNull(result);
    }

    [Fact]
    public void A_word_the_manual_never_uses_lowers_coverage_more_than_a_common_word_raises_it()
    {
        using var index = new ManualIndex(Passages);

        SearchResult result = index.Search("what is the fault voltage", PassagesToCheck);

        Assert.True(result.Coverage < ManualHelper.CoverageLimit + 0.2, $"Coverage was {result.Coverage}");
        Assert.True(result.Coverage < 1);
    }

    [Theory]
    [InlineData("tuning.json")]
    [InlineData("holdout.json")]
    public void Search_stays_as_good_as_when_it_was_measured(string file)
    {
        string folder = Path.Combine(TestPlugins.RepoRoot, "tests", "DriveMate.Tests", "HelperQuestions");
        List<QuestionCase> cases = JsonSerializer.Deserialize<List<QuestionCase>>(
            File.ReadAllText(Path.Combine(folder, file)),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        using var sd100 = new ManualIndex(ManualReader.Read(ManualFor("DriveMate.Plugins.ServoDrive")));
        using var sr8 = new ManualIndex(ManualReader.Read(ManualFor("DriveMate.Plugins.SimpleRemoteIo")));

        var answerable = new List<(QuestionCase Case, SearchResult Result)>();
        var notCovered = new List<(QuestionCase Case, SearchResult Result)>();
        foreach (QuestionCase c in cases)
        {
            SearchResult result = (c.Manual == "sd100" ? sd100 : sr8).Search(c.Question, PassagesToCheck);
            (c.Pages.Length > 0 ? answerable : notCovered).Add((c, result));
        }

        double rightPage = answerable.Count(a => a.Result.Passages.Any(p => a.Case.Pages.Contains(p.Page))) / (double)answerable.Count;
        double refused = answerable.Count(a => !Passes(a.Result)) / (double)answerable.Count;
        double letThrough = notCovered.Count(n => Passes(n.Result)) / (double)notCovered.Count;

        Assert.True(rightPage >= LowestRightPageShare, $"Right page share was {rightPage:0.00}");
        Assert.True(refused <= HighestWronglyRefusedShare, $"Wrongly refused share was {refused:0.00}");
        Assert.True(letThrough <= HighestWronglyLetThroughShare, $"Wrongly let through share was {letThrough:0.00}");
    }

    private static bool Passes(SearchResult result) =>
        result.MissingExactTerm is null && result.Coverage >= ManualHelper.CoverageLimit;

    private static string ManualFor(string plugin) =>
        Path.Combine(TestPlugins.RepoRoot, "src", "Plugins", plugin, "manual.pdf");

    private sealed record QuestionCase(string Manual, string Question, int[] Pages);
}
