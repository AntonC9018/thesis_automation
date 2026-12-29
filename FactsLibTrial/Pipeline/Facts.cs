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

[FactKind]
public sealed record ThesisFront(
    [FactKey] string Thesis,
    string? NameRo,
    string? NameRu,
    int TitlePageCount);

/// <param name="NameRu">
/// Comes from the title page of the thesis, since the list of students has no names in Russian.
/// </param>
[FactKind]
public sealed record ThesisOwner(
    [FactKey] string Thesis,
    Guid Student,
    string? NameRu);

[FactKind]
public sealed record Completeness([FactKey] Guid Student, string Missing);

[FactKind]
public sealed record Package([FactKey] Guid Student, FactFile Zip);
