using System.Collections.Immutable;

namespace MockCohort.Plan;

public enum ThesisType
{
    An,
    Licenta,
    Master,
}

public enum PageLanguage
{
    Ro,
    Ru,
}

public enum PageKind
{
    TitlePage,
    Aviz,
    Formular,
    Declaration,

    /// <summary>Holds nothing a student handed in, such as a blank sheet.</summary>
    Useless,
}

public sealed record Person(
    string Surname,
    string FirstName,
    string SurnameRu,
    string FirstNameRu)
{
    /// <summary>As written in the list of theses, which makes it the identity of the student.</summary>
    public string Name => $"{Surname} {FirstName}";

    public string GetName(PageLanguage language)
    {
        return language switch
        {
            PageLanguage.Ro => Name,
            PageLanguage.Ru => $"{SurnameRu} {FirstNameRu}",
            _ => throw new ArgumentOutOfRangeException(nameof(language)),
        };
    }
}

public sealed record ThesisTitle(
    string Ro,
    string Ru,
    string En)
{
    public string Get(PageLanguage language)
    {
        return language switch
        {
            PageLanguage.Ro => Ro,
            PageLanguage.Ru => Ru,
            _ => throw new ArgumentOutOfRangeException(nameof(language)),
        };
    }
}

public sealed record StudyProgram(
    string GroupPrefix,
    string Code,
    string NameRo,
    string NameRu);

public sealed record Thesis
{
    public required ThesisType Type { get; init; }

    /// <summary>Null while nobody has chosen the thesis.</summary>
    public required Person? Student { get; init; }
    public required Person Supervisor { get; init; }
    public required StudyProgram Program { get; init; }
    public required string Group { get; init; }
    public required ThesisTitle Title { get; init; }
}

/// <summary>What the scanner did to a page.</summary>
public readonly record struct PageCondition(
    int ClockwiseDegrees,
    bool IsNoisy);

public sealed record ScannedPage
{
    public required PageKind Kind { get; init; }

    /// <summary>Null for a page without text.</summary>
    public required PageLanguage? Language { get; init; }

    /// <summary>The name printed on the page, or null if the field was left empty.</summary>
    public required string? StudentName { get; init; }

    /// <summary>The title printed on the page, or null if the field was left empty.</summary>
    public required string? ThesisTitle { get; init; }

    /// <summary>The thesis whose other data is printed on the page.</summary>
    public required Thesis? Thesis { get; init; }

    /// <summary>Whom the page belongs to. Null if nobody can tell, or if it is useless.</summary>
    public required Person? Owner { get; init; }

    /// <summary>Everyone the printed name fits, when it fits several students equally well.</summary>
    public ImmutableArray<Person> Candidates { get; init; } = [];

    /// <summary>Index of an earlier page of the scan that shows the same sheet.</summary>
    public int? DuplicateOfIndex { get; init; }

    public PageCondition Condition { get; init; }
}

/// <summary>What a scan is there to test.</summary>
public enum ScanCase
{
    Plain,
    Russian,
    Rotated,
    Noisy,
    SeveralStudents,
    AmbiguousName,
    MissingPage,
    DuplicatePage,
}

public sealed record Scan(
    string FileName,
    ScanCase Case,
    ImmutableArray<ScannedPage> Pages);

public sealed record ThesisPdf(
    string FileName,
    Thesis Thesis);

public sealed record Cohort
{
    public required int Seed { get; init; }
    public required int Year { get; init; }

    /// <summary>In the order of the workbook.</summary>
    public required ImmutableArray<Thesis> Theses { get; init; }
    public required ImmutableArray<ThesisPdf> ThesisPdfs { get; init; }
    public required ImmutableArray<Scan> Scans { get; init; }

    /// <summary>Only a list, without any documents.</summary>
    public required ImmutableArray<Thesis> LastYearTheses { get; init; }

    public int LastYear => Year - 1;

    /// <summary>Theses a package is made for. Year theses are only in the list.</summary>
    public IEnumerable<Thesis> PackagedTheses => Theses.Where(x =>
        x.Type != ThesisType.An && x.Student is not null);
}
