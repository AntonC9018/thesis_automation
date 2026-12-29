using FactsLib;

namespace FactsLibTrial.Pipeline;

public readonly record struct Year(int Value);

public readonly record struct PageKey(string Pdf, int Number);

public enum FormKind
{
    None,
    TitlePageRo,
    TitlePageRu,
    Aviz,
    Formular,
    Declaration,
}

/// <summary>A student who hands in documents, with their thesis.</summary>
[FactKind]
public sealed record Student(
    [FactKey] Guid Id,
    string Name,
    string Group,
    string Supervisor,
    string TitleRo,
    string TitleRu);

[FactKind]
public sealed record ThesisPdf([FactKey] string Path, FactFile File);

[FactKind]
public sealed record Scan([FactKey] string Path, FactFile File);

[FactKind]
public sealed record Page([FactKey] PageKey Key, FactFile Image, int Dpi);

/// <summary>What OCR reads on a page, kept so that nothing below has to repeat the OCR.</summary>
/// <param name="Upright">The image, turned so that the text is horizontal.</param>
/// <param name="TextRo">The text if the page is in Romanian.</param>
/// <param name="TextRu">The text if the page is in Russian.</param>
[FactKind]
public sealed record PageText(
    [FactKey] PageKey Page,
    FactFile Upright,
    string TextRo,
    string TextRu);

[FactKind]
public sealed record PageContent(
    [FactKey] PageKey Page,
    FormKind Kind,
    string? Name);

[FactKind]
public sealed record PageOwner([FactKey] PageKey Page, Guid Student);

/// <summary>What the first pages of a thesis say.</summary>
/// <param name="NameRo">The author, or null if there is no title page in Romanian.</param>
/// <param name="NameRu">The same in Russian.</param>
/// <param name="TitlePageCount">How many title pages it starts with.</param>
[FactKind]
public sealed record ThesisFront(
    [FactKey] string Thesis,
    string? NameRo,
    string? NameRu,
    int TitlePageCount);

/// <param name="Thesis">The path of the PDF.</param>
/// <param name="Student">The id of the student.</param>
/// <param name="NameRu">
/// The student's name in Russian, if the thesis has it. The list of students has none.
/// </param>
[FactKind]
public sealed record ThesisOwner(
    [FactKey] string Thesis,
    Guid Student,
    string? NameRu);

/// <param name="Student">The id of the student.</param>
/// <param name="Missing">What there is no ZIP without, or empty if there is one.</param>
[FactKind]
public sealed record Completeness([FactKey] Guid Student, string Missing);

[FactKind]
public sealed record Package([FactKey] Guid Student, FactFile Zip);
