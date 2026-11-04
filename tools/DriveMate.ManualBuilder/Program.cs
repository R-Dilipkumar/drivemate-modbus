using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

// Turns a manual's text source into a PDF. Each "@page" starts a new page, so the page numbers
// are decided by the source and can be tested. It's run by hand when a manual changes:
//   dotnet run --project tools/DriveMate.ManualBuilder -- <source.txt> <output.pdf>

const double MarginPoints = 56;
const double TopPoints = 780;
const double BottomLimitPoints = 72;
const double FooterYPoints = 40;
const double BodySize = 11;
const double HeadingSize = 14;
const double TitleSize = 26;
const double SubtitleSize = 14;
const double FooterSize = 9;
const double LineGap = 15;
const double ParagraphGap = 22;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: <source.txt> <output.pdf>");
    return 1;
}

string[] sourceLines = File.ReadAllLines(args[0]);
string manualName = sourceLines.First(l => l.StartsWith("@title ", StringComparison.Ordinal))["@title ".Length..];

using var builder = new PdfDocumentBuilder();
builder.DocumentInformation.Title = manualName + " sample manual";
PdfDocumentBuilder.AddedFont regular = builder.AddStandard14Font(Standard14Font.Helvetica);
PdfDocumentBuilder.AddedFont bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);

int pageNumber = 0;
PdfPageBuilder page = NewPage();
double y = TopPoints;

foreach (string line in sourceLines.Where(l => l.Length > 0))
{
    if (line == "@page")
    {
        page = NewPage();
        y = TopPoints;
        continue;
    }

    int space = line.IndexOf(' ');
    string command = line[..space];
    string text = line[(space + 1)..];
    switch (command)
    {
        case "@title":
            y -= 40;
            WriteWrapped(text, TitleSize, bold, TitleSize + 6);
            break;
        case "@subtitle":
            WriteWrapped(text, SubtitleSize, regular, SubtitleSize + 6);
            y -= 20;
            break;
        case "@h":
            y -= 8;
            WriteWrapped(text, HeadingSize, bold, ParagraphGap);
            break;
        case "@text":
            WriteWrapped(text, BodySize, regular, LineGap);
            y -= ParagraphGap - LineGap;
            break;
        default:
            throw new InvalidOperationException($"Unknown line in the manual source: {line}");
    }
}

File.WriteAllBytes(args[1], builder.Build());
Console.WriteLine($"Wrote {args[1]}: {pageNumber} pages.");
return 0;

PdfPageBuilder NewPage()
{
    pageNumber++;
    PdfPageBuilder newPage = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
    newPage.AddText($"{manualName} sample manual, page {pageNumber}", FooterSize, new PdfPoint(MarginPoints, FooterYPoints), regular);
    return newPage;
}

void WriteWrapped(string text, double size, PdfDocumentBuilder.AddedFont font, double lineGap)
{
    double maxWidth = page.PageSize.Width - (2 * MarginPoints);
    string current = "";
    foreach (string word in text.Split(' '))
    {
        string attempt = current.Length == 0 ? word : current + " " + word;
        if (Width(attempt, size, font) > maxWidth && current.Length > 0)
        {
            WriteLine(current, size, font, lineGap);
            current = word;
        }
        else
        {
            current = attempt;
        }
    }

    WriteLine(current, size, font, lineGap);
}

void WriteLine(string text, double size, PdfDocumentBuilder.AddedFont font, double lineGap)
{
    if (y < BottomLimitPoints)
    {
        // Page numbers come from the source, so running over would silently make them wrong.
        throw new InvalidOperationException($"Page {pageNumber} is too long, at: {text}");
    }

    page.AddText(text, size, new PdfPoint(MarginPoints, y), font);
    y -= lineGap;
}

double Width(string text, double size, PdfDocumentBuilder.AddedFont font)
{
    IReadOnlyList<Letter> letters = page.MeasureText(text, size, new PdfPoint(0, 0), font);
    return letters.Count == 0 ? 0 : letters[^1].BoundingBox.Right;
}
