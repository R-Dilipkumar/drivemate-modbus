using Microsoft.Data.Sqlite;

namespace DriveMate.Assistant;

/// <summary>What a search found, and whether the manual seems to cover the question at all.</summary>
/// <param name="Passages">The best passages first. Empty when nothing matched.</param>
/// <param name="Coverage">0 to 1: how much of the question's meaning the best passage contains.</param>
/// <param name="MissingExactTerm">A code in the question that the manual never mentions, or null.</param>
public sealed record SearchResult(IReadOnlyList<ManualPassage> Passages, double Coverage, string? MissingExactTerm);

/// <summary>
/// Keyword search over one manual, using SQLite's full text search (FTS5) in memory. The index is
/// rebuilt each time a manual is opened, which takes moments for a manual this size.
/// </summary>
public sealed class ManualIndex : IDisposable
{
    // Headings say what a paragraph is about, so a match there counts for more.
    private const double HeadingWeight = 3.0;
    private const double BodyWeight = 1.0;

    // Only this many top matches are looked at closely.
    private const int CandidateCount = 20;

    private readonly SqliteConnection _connection;
    private readonly IReadOnlyList<ManualPassage> _passages;
    private readonly Lock _lock = new();

    public ManualIndex(IReadOnlyList<ManualPassage> passages)
    {
        _passages = passages;
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using SqliteCommand create = _connection.CreateCommand();

        // The porter tokenizer reduces words to their stem, so "faults" also finds "fault".
        create.CommandText = "CREATE VIRTUAL TABLE passages USING fts5(heading, body, tokenize = 'porter unicode61');";
        create.ExecuteNonQuery();

        using SqliteTransaction transaction = _connection.BeginTransaction();
        using SqliteCommand insert = _connection.CreateCommand();
        insert.CommandText = "INSERT INTO passages (rowid, heading, body) VALUES ($id, $heading, $body);";
        SqliteParameter id = insert.Parameters.Add("$id", SqliteType.Integer);
        SqliteParameter heading = insert.Parameters.Add("$heading", SqliteType.Text);
        SqliteParameter body = insert.Parameters.Add("$body", SqliteType.Text);
        for (int i = 0; i < passages.Count; i++)
        {
            id.Value = i;
            heading.Value = passages[i].Heading;
            body.Value = passages[i].Text;
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Every paragraph in the same section as this passage, in page order.</summary>
    public IReadOnlyList<ManualPassage> SectionOf(ManualPassage passage) =>
        _passages.Where(p => p.SectionNumber == passage.SectionNumber).ToList();

    public SearchResult Search(string question, int limit)
    {
        QuestionTerms terms = QuestionTerms.From(question);
        lock (_lock)
        {
            foreach (string exactTerm in terms.ExactTerms)
            {
                if (FindPassagesWith(exactTerm).Count == 0)
                {
                    return new SearchResult([], 0, exactTerm);
                }
            }

            List<string> allTerms = [.. terms.Words, .. terms.ExactTerms];
            if (allTerms.Count == 0)
            {
                return new SearchResult([], 0, null);
            }

            Dictionary<string, HashSet<int>> passagesByTerm = allTerms.ToDictionary(t => t, FindPassagesWith);
            Dictionary<string, double> weights = allTerms.ToDictionary(t => t, t => Rarity(passagesByTerm[t].Count));
            double totalWeight = weights.Values.Sum();

            List<(int Row, double Coverage)> ranked = FindCandidates(allTerms)
                .Select(row => (Row: row, Coverage: CoverageOf(row, allTerms, passagesByTerm, weights, totalWeight)))
                .OrderByDescending(c => c.Coverage)
                .ToList();

            // One passage from each section, so one long section can't push out every other place
            // that might hold the answer.
            List<ManualPassage> bestOfEachSection = ranked
                .Select(c => _passages[c.Row])
                .DistinctBy(p => p.SectionNumber)
                .Take(limit)
                .ToList();

            return new SearchResult(bestOfEachSection, ranked.Count == 0 ? 0 : ranked[0].Coverage, null);
        }
    }

    public void Dispose() => _connection.Dispose();

    // A word found in few passages says more about what's being asked than a word found in many.
    // A word the manual never uses gets the highest weight, so a question about something the manual
    // doesn't mention, such as "voltage", can't pass on common words like "maximum" alone.
    private double Rarity(int passagesWithTerm) => Math.Log(1.0 + (_passages.Count / (1.0 + passagesWithTerm)));

    private static double CoverageOf(
        int row,
        List<string> terms,
        Dictionary<string, HashSet<int>> passagesByTerm,
        Dictionary<string, double> weights,
        double totalWeight)
    {
        double found = terms.Where(t => passagesByTerm[t].Contains(row)).Sum(t => weights[t]);
        return found / totalWeight;
    }

    private HashSet<int> FindPassagesWith(string term)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT rowid FROM passages WHERE passages MATCH $term;";
        command.Parameters.AddWithValue("$term", Quote(term));

        var rows = new HashSet<int>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0));
        }

        return rows;
    }

    private List<int> FindCandidates(List<string> terms)
    {
        using SqliteCommand command = _connection.CreateCommand();

        // bm25 is the standard keyword ranking formula. SQLite gives better matches lower numbers.
        command.CommandText =
            "SELECT rowid FROM passages WHERE passages MATCH $query ORDER BY bm25(passages, $headingWeight, $bodyWeight) LIMIT $limit;";
        command.Parameters.AddWithValue("$query", string.Join(" OR ", terms.Select(Quote)));
        command.Parameters.AddWithValue("$headingWeight", HeadingWeight);
        command.Parameters.AddWithValue("$bodyWeight", BodyWeight);
        command.Parameters.AddWithValue("$limit", CandidateCount);

        var rows = new List<int>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0));
        }

        return rows;
    }

    // Quoting makes FTS5 treat the text as plain words, so a user's text can't be read as search commands.
    private static string Quote(string term) => "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
