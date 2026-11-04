using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DriveMate.Assistant;

/// <summary>Runs an AI model on the PC. Kept behind this interface so everything else can be tested without one.</summary>
public interface IAnswerModel
{
    Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken);
}

public enum HelperOutcome
{
    /// <summary>An AI answer that passed the checks, with its sources.</summary>
    Answered,

    /// <summary>No AI answer, but these parts of the manual may help.</summary>
    PassagesOnly,

    /// <summary>The manual does not cover this. Nothing is guessed.</summary>
    NotCovered,
}

/// <param name="Text">The answer, or the reason there isn't one.</param>
/// <param name="Sources">Where the answer came from. These pages come from the PDF, never from the model.</param>
public sealed record HelperAnswer(HelperOutcome Outcome, string Text, IReadOnlyList<ManualPassage> Sources);

/// <summary>
/// Answers a question from one manual. There are three separate guards against guessing:
/// code decides whether the manual covers the question before any model runs, the model is told
/// to answer only from the text it's given, and code checks the model's numbers afterwards.
/// </summary>
public sealed partial class ManualHelper
{
    /// <summary>
    /// How much of a question the best passage must contain. It was chosen from
    /// tests/DriveMate.Tests/HelperQuestions/tuning.json. A low limit lets more through to the model,
    /// and a high limit refuses questions the manual can answer but in different words.
    /// </summary>
    public const double CoverageLimit = 0.35;

    /// <summary>What the model must say when the text doesn't answer the question.</summary>
    public const string NotCoveredWord = "NOT_COVERED";

    private const int SectionsToUse = 3;
    private const string SourcesLabel = "SOURCES:";

    private readonly ManualIndex _index;
    private readonly IAnswerModel? _model;

    /// <param name="model">Null means no model is installed, so only search results are shown.</param>
    public ManualHelper(ManualIndex index, IAnswerModel? model)
    {
        _index = index;
        _model = model;
    }

    public async Task<HelperAnswer> AskAsync(string question, CancellationToken cancellationToken = default)
    {
        SearchResult search = _index.Search(question, SectionsToUse);
        if (search.MissingExactTerm is not null)
        {
            return new HelperAnswer(HelperOutcome.NotCovered, $"The manual doesn't mention {search.MissingExactTerm}.", []);
        }

        if (search.Passages.Count == 0 || search.Coverage < CoverageLimit)
        {
            return new HelperAnswer(HelperOutcome.NotCovered, "The manual doesn't seem to cover this.", []);
        }

        if (_model is null)
        {
            return new HelperAnswer(
                HelperOutcome.PassagesOnly,
                "No AI model is installed, so here are the closest parts of the manual.",
                search.Passages);
        }

        List<IReadOnlyList<ManualPassage>> sections = search.Passages.Select(_index.SectionOf).ToList();
        string reply;
        try
        {
            reply = await _model.CompleteAsync(BuildInstructions(sections), question, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelFailedException ex)
        {
            return new HelperAnswer(
                HelperOutcome.PassagesOnly,
                $"The AI model failed ({ex.Message}), so here are the closest parts of the manual.",
                search.Passages);
        }

        return CheckReply(reply, question, sections, search.Passages);
    }

    /// <summary>The text the model is given. The numbers let it say which extract it used.</summary>
    public static string BuildInstructions(IReadOnlyList<IReadOnlyList<ManualPassage>> sections)
    {
        var text = new StringBuilder();
        text.AppendLine("You answer questions about a device using only the manual extracts below.");
        text.AppendLine("Rules:");
        text.AppendLine("- Use only what the extracts say. Do not use anything else you know.");
        text.AppendLine($"- If the extracts do not answer the question, reply with only the word {NotCoveredWord}.");
        text.AppendLine("- Answer in one to three short sentences.");
        text.AppendLine($"- End with a line such as \"{SourcesLabel} 1, 2\" listing the extracts you used.");
        text.AppendLine();
        for (int i = 0; i < sections.Count; i++)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Extract {i + 1}: {sections[i][0].Heading}");
            text.AppendLine(string.Join(' ', sections[i].Select(p => p.Text)));
            text.AppendLine();
        }

        return text.ToString();
    }

    private static HelperAnswer CheckReply(
        string reply,
        string question,
        List<IReadOnlyList<ManualPassage>> sections,
        IReadOnlyList<ManualPassage> closestPassages)
    {
        if (reply.Contains(NotCoveredWord, StringComparison.OrdinalIgnoreCase))
        {
            return new HelperAnswer(HelperOutcome.NotCovered, "The manual doesn't seem to cover this.", []);
        }

        (string answer, List<int> sourceNumbers) = SplitOffSources(reply, sections.Count);
        if (answer.Length == 0)
        {
            return new HelperAnswer(HelperOutcome.PassagesOnly, "The AI gave no answer, so here are the closest parts of the manual.", closestPassages);
        }

        // A number the model made up is the most dangerous mistake here, so every number and code
        // in the answer must be in the text it was given, or in the question itself.
        string allowedText = string.Join(' ', sections.SelectMany(s => s.Select(p => p.Heading + " " + p.Text))) + " " + question;
        HashSet<string> allowed = NumbersAndCodes(allowedText);
        string? invented = NumbersAndCodes(WithoutListMarkers(answer)).FirstOrDefault(n => !allowed.Contains(n));
        if (invented is not null)
        {
            return new HelperAnswer(
                HelperOutcome.PassagesOnly,
                $"The AI's answer was dropped, because it said \"{invented}\" and the manual text doesn't. Here are the closest parts of the manual.",
                closestPassages);
        }

        // If the model didn't say which extracts it used, or named ones that don't exist, show all of them.
        IEnumerable<IReadOnlyList<ManualPassage>> usedSections = sourceNumbers.Count > 0
            ? sourceNumbers.Select(n => sections[n - 1])
            : sections;
        List<ManualPassage> sources = usedSections.Select(s => s[0]).ToList();
        return new HelperAnswer(HelperOutcome.Answered, answer, sources);
    }

    private static (string Answer, List<int> SourceNumbers) SplitOffSources(string reply, int sectionCount)
    {
        int labelAt = reply.LastIndexOf(SourcesLabel, StringComparison.OrdinalIgnoreCase);
        if (labelAt < 0)
        {
            return (reply.Trim(), []);
        }

        List<int> numbers = Number().Matches(reply[(labelAt + SourcesLabel.Length)..])
            .Select(m => int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0)
            .Where(n => n >= 1 && n <= sectionCount)
            .Distinct()
            .ToList();
        return (reply[..labelAt].Trim(), numbers);
    }

    private static HashSet<string> NumbersAndCodes(string text)
    {
        return NumberOrCode().Matches(text.Replace(",", "", StringComparison.Ordinal))
            .Select(m => m.Value.ToUpperInvariant())
            .ToHashSet();
    }

    // "1. Let it cool" is a list, not a fact the manual has to contain.
    private static string WithoutListMarkers(string text) => ListMarker().Replace(text, "");

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    // Finds F004, AB-100, 5.5 and 3000. A sentence's final full stop isn't part of a number.
    [GeneratedRegex(@"\b[A-Za-z]+-?\d+\b|\d+(?:\.\d+)?")]
    private static partial Regex NumberOrCode();

    [GeneratedRegex(@"^\s*\d+[.)]\s", RegexOptions.Multiline)]
    private static partial Regex ListMarker();
}

/// <summary>The model could not produce a reply. The message is written for the user.</summary>
public sealed class ModelFailedException : Exception
{
    public ModelFailedException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
