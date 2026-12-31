namespace MediaEngine.Domain.Models;

/// <summary>Transient local text with the exact location of its paragraph in a verified copy.</summary>
public sealed record BookParagraph(string Text, string Locator)
{
    public override string ToString() => "Local book paragraph";
}
