using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace DriveMate.Assistant;

/// <summary>
/// Turns a PDF into paragraphs that remember their page and heading. A PDF has no idea what a
/// paragraph or heading is. It only stores letters at positions, so these are worked out from
/// letter size and the gaps between lines.
/// </summary>
public static class ManualReader
{
    // Text larger than this many times the usual size is a heading.
    private const double HeadingSizeRatio = 1.1;

    // Lines further apart than this many times the text size start a new paragraph.
    private const double ParagraphGapRatio = 1.6;

    // A line must repeat on this share of pages, near the page's edge, to be a header or footer.
    private const double RepeatedLinePageShare = 0.5;
    private const double PageEdgeShare = 0.12;
    private const int FewestPagesToSpotRepeats = 3;

    public static IReadOnlyList<ManualPassage> Read(string pdfPath)
    {
        if (!File.Exists(pdfPath))
        {
            throw new ManualUnreadableException($"The manual was not found at {pdfPath}.");
        }

        try
        {
            using PdfDocument document = PdfDocument.Open(pdfPath);
            return ReadDocument(document);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ManualUnreadableException($"The manual could not be opened: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is PdfDocumentFormatException or PdfDocumentEncryptedException)
        {
            throw new ManualUnreadableException("The manual is not a readable PDF, or it is password protected.", ex);
        }
    }

    private static List<ManualPassage> ReadDocument(PdfDocument document)
    {
        List<PageLine> lines = document.GetPages().SelectMany(ReadLines).ToList();
        if (lines.Count == 0)
        {
            throw new ManualUnreadableException(
                "The manual has no text to search. It may be scanned pictures of pages, which this helper can't read.");
        }

        double bodySize = FindUsualTextSize(lines);
        lines = RemoveHeadersAndFooters(lines, document.NumberOfPages);
        return BuildPassages(lines, bodySize);
    }

    private static IEnumerable<PageLine> ReadLines(Page page)
    {
        // Words on one line share a baseline, the invisible line that letters sit on.
        return page.GetWords()
            .Where(w => w.Letters.Count > 0)
            .GroupBy(w => Math.Round(w.Letters[0].StartBaseLine.Y))
            .OrderByDescending(group => group.Key)
            .Select(group =>
            {
                List<Word> words = group.OrderBy(w => w.BoundingBox.Left).ToList();
                return new PageLine(
                    string.Join(' ', words.Select(w => w.Text)),
                    page.Number,
                    group.Key,
                    page.Height,
                    words[0].Letters[0].PointSize,
                    words.Sum(w => w.Letters.Count));
            });
    }

    private static double FindUsualTextSize(List<PageLine> lines)
    {
        return lines
            .GroupBy(line => line.Size)
            .OrderByDescending(group => group.Sum(line => line.LetterCount))
            .First()
            .Key;
    }

    private static List<PageLine> RemoveHeadersAndFooters(List<PageLine> lines, int pageCount)
    {
        if (pageCount < FewestPagesToSpotRepeats)
        {
            return lines;
        }

        // The page number changes on each page, so digits are ignored when comparing lines.
        HashSet<string> repeated = lines
            .Where(line => line.IsNearPageEdge(PageEdgeShare))
            .GroupBy(line => line.TextWithoutDigits)
            .Where(group => group.Select(line => line.Page).Distinct().Count() >= pageCount * RepeatedLinePageShare)
            .Select(group => group.Key)
            .ToHashSet();

        return lines
            .Where(line => !(line.IsNearPageEdge(PageEdgeShare) && repeated.Contains(line.TextWithoutDigits)))
            .ToList();
    }

    private static List<ManualPassage> BuildPassages(List<PageLine> lines, double bodySize)
    {
        var passages = new List<ManualPassage>();
        var paragraph = new List<string>();
        string heading = "";
        int section = 0;
        int paragraphPage = 0;
        PageLine? previous = null;

        void FinishParagraph()
        {
            if (paragraph.Count > 0)
            {
                passages.Add(new ManualPassage(paragraphPage, heading, string.Join(' ', paragraph), section));
                paragraph.Clear();
            }
        }

        foreach (PageLine line in lines)
        {
            bool isHeading = line.Size > bodySize * HeadingSizeRatio;
            bool newPage = previous is not null && line.Page != previous.Page;

            if (isHeading)
            {
                FinishParagraph();

                // Heading lines in a row are one heading that wrapped, or a title and subtitle.
                bool continuesHeading = previous is not null && !newPage && previous.Size > bodySize * HeadingSizeRatio;
                heading = continuesHeading ? heading + " " + line.Text : line.Text;
                if (!continuesHeading)
                {
                    section++;
                }
            }
            else
            {
                bool wideGap = previous is not null && !newPage && previous.Y - line.Y > bodySize * ParagraphGapRatio;
                if (newPage || wideGap)
                {
                    FinishParagraph();
                }

                if (newPage)
                {
                    // A heading carried over to a new page is a new section, so that a section
                    // always has one page number to show.
                    section++;
                }

                if (paragraph.Count == 0)
                {
                    paragraphPage = line.Page;
                }

                paragraph.Add(line.Text);
            }

            previous = line;
        }

        FinishParagraph();
        return passages;
    }

    private sealed record PageLine(string Text, int Page, double Y, double PageHeight, double Size, int LetterCount)
    {
        public string TextWithoutDigits => string.Concat(Text.Where(c => !char.IsDigit(c)));

        public bool IsNearPageEdge(double share) => Y < PageHeight * share || Y > PageHeight * (1 - share);
    }
}
