namespace DriveMate.Assistant;

/// <summary>
/// One paragraph of a manual. The page and heading are stored with it when the PDF is read,
/// so a page number shown to the user always comes from the PDF and never from an AI model.
/// </summary>
/// <param name="SectionNumber">Paragraphs under the same heading on the same page share this number.</param>
public sealed record ManualPassage(int Page, string Heading, string Text, int SectionNumber);

/// <summary>The manual could not be used. The message is written for the user.</summary>
public sealed class ManualUnreadableException : Exception
{
    public ManualUnreadableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
