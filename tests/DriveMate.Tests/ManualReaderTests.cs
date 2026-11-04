using DriveMate.Assistant;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace DriveMate.Tests;

public sealed class ManualReaderTests
{
    private static readonly string Sd100Pdf = Path.Combine(
        TestPlugins.RepoRoot, "src", "Plugins", "DriveMate.Plugins.ServoDrive", "manual.pdf");

    [Fact]
    public void Each_passage_keeps_the_page_and_heading_it_came_from()
    {
        IReadOnlyList<ManualPassage> passages = ManualReader.Read(Sd100Pdf);

        ManualPassage cause = Assert.Single(passages, p => p.Text.StartsWith("Cause: the most common", StringComparison.Ordinal));
        Assert.Equal(7, cause.Page);
        Assert.Equal("Fault F004: Overcurrent", cause.Heading);
    }

    [Fact]
    public void Lines_that_wrapped_are_joined_into_one_paragraph()
    {
        IReadOnlyList<ManualPassage> passages = ManualReader.Read(Sd100Pdf);

        // This sentence is longer than a line of the PDF, so it spans two lines there.
        Assert.Contains(passages, p => p.Text.Contains("A fault sets Enable back to 0, and the motor slows to a stop", StringComparison.Ordinal)
            && p.Text.Contains("You must set Enable to 1 again yourself.", StringComparison.Ordinal));
    }

    [Fact]
    public void Repeated_page_footers_are_not_treated_as_manual_text()
    {
        IReadOnlyList<ManualPassage> passages = ManualReader.Read(Sd100Pdf);

        Assert.DoesNotContain(passages, p => p.Text.Contains("sample manual, page", StringComparison.Ordinal));
    }

    [Fact]
    public void The_same_section_on_a_new_page_counts_as_a_new_section()
    {
        string path = WritePdf(("Long topic", "First part."), (null, "Second part."));

        IReadOnlyList<ManualPassage> passages = ManualReader.Read(path);

        Assert.Equal("Long topic", passages[1].Heading);
        Assert.Equal(2, passages[1].Page);
        Assert.NotEqual(passages[0].SectionNumber, passages[1].SectionNumber);
    }

    [Fact]
    public void A_pdf_with_no_text_gives_a_clear_error()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pdf");
        using (var builder = new PdfDocumentBuilder())
        {
            builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            File.WriteAllBytes(path, builder.Build());
        }

        ManualUnreadableException error = Assert.Throws<ManualUnreadableException>(() => ManualReader.Read(path));
        Assert.Contains("no text", error.Message, StringComparison.Ordinal);
        File.Delete(path);
    }

    [Fact]
    public void A_damaged_pdf_gives_a_clear_error()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pdf");
        File.WriteAllText(path, "This is not a PDF.");

        Assert.Throws<ManualUnreadableException>(() => ManualReader.Read(path));
        File.Delete(path);
    }

    [Fact]
    public void A_missing_pdf_gives_a_clear_error()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pdf");

        Assert.Throws<ManualUnreadableException>(() => ManualReader.Read(path));
    }

    // Each item is one page, with an optional heading.
    private static string WritePdf(params (string? Heading, string Text)[] pages)
    {
        const double Left = 56;
        const double HeadingY = 700;
        const double TextY = 670;

        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pdf");
        using var builder = new PdfDocumentBuilder();
        PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach ((string? heading, string text) in pages)
        {
            PdfPageBuilder page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            if (heading is not null)
            {
                page.AddText(heading, 14, new PdfPoint(Left, HeadingY), font);
            }

            page.AddText(text, 11, new PdfPoint(Left, TextY), font);
        }

        File.WriteAllBytes(path, builder.Build());
        return path;
    }
}
