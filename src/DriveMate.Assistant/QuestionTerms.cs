using System.Text.RegularExpressions;

namespace DriveMate.Assistant;

/// <summary>
/// The parts of a question that matter for searching.
/// </summary>
/// <param name="Words">Ordinary words, with words like "what" and "the" removed.</param>
/// <param name="ExactTerms">
/// Terms that must be found exactly, such as F099 or "address 999". A near match is useless here,
/// because F002 is not an answer to a question about F099.
/// </param>
public sealed partial record QuestionTerms(IReadOnlyList<string> Words, IReadOnlyList<string> ExactTerms)
{
    private static readonly HashSet<string> IgnoredWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "after", "all", "am", "an", "and", "any", "are", "as", "at", "be", "been", "before", "but",
        "by", "can", "could", "did", "do", "does", "doing", "for", "from", "get", "give", "got", "had", "has",
        "have", "how", "i", "if", "in", "into", "is", "it", "its", "just", "like", "may", "me", "might", "much",
        "must", "my", "need", "needs", "not", "of", "on", "or", "our", "please", "shall", "should", "so", "some",
        "tell", "than", "that", "the", "their", "them", "then", "there", "these", "they", "this", "to", "too", "up",
        "us", "very", "was", "we", "were", "what", "whats", "when", "where", "which", "who", "why", "will", "with",
        "would", "you", "your",
    };

    public static QuestionTerms From(string question)
    {
        var exactTerms = new List<string>();
        foreach (Match match in AddressNumber().Matches(question))
        {
            exactTerms.Add(match.Groups["number"].Value);
        }

        foreach (Match match in NamedChannel().Matches(question))
        {
            exactTerms.Add(match.Value);
        }

        var words = new List<string>();
        foreach (Match match in Token().Matches(question))
        {
            string token = match.Value.Replace('’', '\'');
            if (token.EndsWith("'s", StringComparison.OrdinalIgnoreCase))
            {
                token = token[..^2];
            }
            else if (token.Contains('\'', StringComparison.Ordinal))
            {
                // Words like "won't" and "don't" say nothing about the subject.
                continue;
            }

            if (LooksLikeACode(token))
            {
                exactTerms.Add(token);
            }
            else if (!IgnoredWords.Contains(token) && !char.IsDigit(token[0]))
            {
                words.Add(token.ToLowerInvariant());
            }
        }

        return new QuestionTerms(
            words.Distinct().ToList(),
            exactTerms.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    // A code mixes letters and digits, such as F004 or AB-100.
    private static bool LooksLikeACode(string token) => token.Any(char.IsLetter) && token.Any(char.IsDigit);

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:['’.-][\p{L}\p{N}]+)*")]
    private static partial Regex Token();

    // A number straight after these words names one specific place, unlike "4000 rpm". People say
    // "address" and "register" for the same thing, so only the number has to be found.
    [GeneratedRegex(@"\b(?:address|register)\s+(?<number>\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AddressNumber();

    // "Input 5" must be found as those two words together. The 5 alone could be "5 volts".
    [GeneratedRegex(@"\b(?:port|fault|code|error|unit|input|output|analog)\s+\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamedChannel();
}
