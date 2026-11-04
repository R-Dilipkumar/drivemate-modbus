using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DriveMate.Assistant;

/// <summary>Runs an AI model on the PC. Kept behind this interface so everything else can be tested without one.</summary>
public interface IAnswerModel
{
    Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken);
}

/// <summary>Where the helper gets its AI model. Null means none is installed, which is a normal state.</summary>
public interface IAnswerModelSource
{
    /// <summary>Tells the person using the app about the model, in one sentence.</summary>
    string Description { get; }

    /// <summary>Loads the model the first time it's needed, because it takes seconds and uses a lot of memory.</summary>
    /// <exception cref="ModelFailedException">A model file is there, but it wouldn't load.</exception>
    Task<IAnswerModel?> GetModelAsync(CancellationToken cancellationToken);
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

    // A section is shown as a source if it shares this much of what the best section shares with the answer.
    private const double SourceShareOfBest = 0.7;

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
                "No AI model is available, so here are the closest parts of the manual.",
                search.Passages);
        }

        List<IReadOnlyList<ManualPassage>> sections = search.Passages.Select(_index.SectionOf).ToList();
        string reply;
        try
        {
            // A model can't always stop straight away, but the person asking shouldn't have to wait for it.
            reply = await _model.CompleteAsync(BuildInstructions(sections), question, cancellationToken)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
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

    /// <summary>The text the model is given.</summary>
    public static string BuildInstructions(IReadOnlyList<IReadOnlyList<ManualPassage>> sections)
    {
        var text = new StringBuilder();
        text.AppendLine("You answer questions about a device using only the manual extracts below.");
        text.AppendLine("Rules:");
        text.AppendLine("- Use only what the extracts say. Do not use anything else you know.");
        text.AppendLine($"- If the extracts say nothing that helps answer the question, reply with only the word {NotCoveredWord}.");
        text.AppendLine("- A question starting with Is, Does, Do or Can is answered by saying Yes or No and why, when the extracts say what happens.");
        text.AppendLine("- Answer other questions directly, without starting with Yes or No.");
        text.AppendLine("- Answer in one to three short sentences.");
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

        string answer = reply.Trim();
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

        return new HelperAnswer(HelperOutcome.Answered, answer, FindSources(answer, sections));
    }

    /// <summary>
    /// Works out which sections an answer came from by the words they share. The model isn't asked,
    /// because small models garble citations, and a page shown to the user must be reliable.
    /// </summary>
    private static List<ManualPassage> FindSources(string answer, List<IReadOnlyList<ManualPassage>> sections)
    {
        HashSet<string> answerWords = WordsIn(answer);
        List<(ManualPassage First, int Shared)> scored = sections
            .Select(s => (First: s[0], Shared: WordsIn(string.Join(' ', s.Select(p => p.Text))).Count(answerWords.Contains)))
            .OrderByDescending(s => s.Shared)
            .ToList();

        int best = scored[0].Shared;
        return scored
            .Where(s => s.Shared >= best * SourceShareOfBest)
            .Select(s => s.First)
            .ToList();
    }

    private static HashSet<string> WordsIn(string text) =>
        Word().Matches(text).Select(m => m.Value.ToLowerInvariant()).ToHashSet();

    private static HashSet<string> NumbersAndCodes(string text)
    {
        return NumberOrCode().Matches(text.Replace(",", "", StringComparison.Ordinal))
            .Select(m => m.Value.ToUpperInvariant())
            .ToHashSet();
    }

    // "1. Let it cool" is a list, not a fact the manual has to contain.
    private static string WithoutListMarkers(string text) => ListMarker().Replace(text, "");

    // Words of three letters or more, so that "the" and "is" don't count as shared.
    [GeneratedRegex(@"[\p{L}\p{N}]{3,}")]
    private static partial Regex Word();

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
