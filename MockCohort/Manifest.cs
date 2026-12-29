using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MockCohort.Plan;

namespace MockCohort;

/// <summary>
/// The whole cohort as text: the list, what is on each page, and the result a pipeline should reach.
/// It is enough to test a pipeline without OCR.
/// </summary>
public sealed record Manifest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };

    public required int Seed { get; init; }
    public required int Year { get; init; }
    public required IReadOnlyList<ThesisEntry> Theses { get; init; }
    public required IReadOnlyList<ThesisPdfEntry> ThesisPdfs { get; init; }
    public required IReadOnlyList<ScanEntry> Scans { get; init; }
    public required IReadOnlyList<ExpectedPackage> Expected { get; init; }
    public required IReadOnlyList<ThesisEntry> LastYearTheses { get; init; }

    public sealed record ThesisEntry(
        ThesisType Type,
        string? Student,
        string Group,
        string Supervisor,
        string TitleRo,
        string TitleRu,
        string TitleEn);

    /// <param name="TitlePageNames">The author on the Romanian and then the Russian title page.</param>
    public sealed record ThesisPdfEntry(
        string File,
        IReadOnlyList<string> TitlePageNames,
        string Owner);

    public sealed record ScanEntry(
        string File,
        ScanCase Case,
        IReadOnlyList<PageEntry> Pages);

    /// <param name="Name">What is printed on the page, or null if it has no name.</param>
    /// <param name="Candidates">Everyone the name fits, if it does not settle the owner.</param>
    /// <param name="DuplicateOf">Number of an earlier page that shows the same sheet.</param>
    public sealed record PageEntry(
        int Number,
        PageKind Kind,
        PageLanguage? Language,
        string? Name,
        string? Title,
        int ClockwiseDegrees,
        bool IsNoisy,
        string? Owner,
        IReadOnlyList<string> Candidates,
        int? DuplicateOf);

    public sealed record PageReference(
        string File,
        int Number);

    /// <param name="TitlePageRu">Optional, so it is never among the missing ones.</param>
    public sealed record ExpectedPackage(
        string Student,
        string? ThesisPdf,
        IReadOnlyList<PageReference> TitlePageRo,
        IReadOnlyList<PageReference> TitlePageRu,
        IReadOnlyList<PageReference> Aviz,
        IReadOnlyList<PageReference> Formular,
        IReadOnlyList<PageReference> Declaration,
        IReadOnlyList<string> Missing);

    public static Manifest FromJson(ReadOnlySpan<byte> json)
    {
        return JsonSerializer.Deserialize<Manifest>(json, JsonOptions)
            ?? throw new JsonException("The manifest is null.");
    }

    public byte[] ToJson()
    {
        return [.. JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions), (byte) '\n'];
    }

    public static Manifest Create(Cohort cohort)
    {
        return new()
        {
            Seed = cohort.Seed,
            Year = cohort.Year,
            Theses = [.. cohort.Theses.Select(CreateThesis)],
            ThesisPdfs = [.. cohort.ThesisPdfs.Select(CreateThesisPdf)],
            Scans = [.. cohort.Scans.Select(CreateScan)],
            Expected = [.. cohort.PackagedTheses.Select(x => CreateExpected(cohort, x.Student!))],
            LastYearTheses = [.. cohort.LastYearTheses.Select(CreateThesis)],
        };
    }

    private static ThesisEntry CreateThesis(Thesis thesis)
    {
        return new(
            Type: thesis.Type,
            Student: thesis.Student?.Name,
            Group: thesis.Group,
            Supervisor: thesis.Supervisor.Name,
            TitleRo: thesis.Title.Ro,
            TitleRu: thesis.Title.Ru,
            TitleEn: thesis.Title.En);
    }

    private static ThesisPdfEntry CreateThesisPdf(ThesisPdf pdf)
    {
        var student = pdf.Thesis.Student!;
        return new(
            File: pdf.FileName,
            TitlePageNames: [student.GetName(PageLanguage.Ro), student.GetName(PageLanguage.Ru)],
            Owner: student.Name);
    }

    private static ScanEntry CreateScan(Scan scan)
    {
        return new(
            File: scan.FileName,
            Case: scan.Case,
            Pages: [.. scan.Pages.Select((x, i) => CreatePage(x, i + 1))]);
    }

    private static PageEntry CreatePage(ScannedPage page, int number)
    {
        return new(
            Number: number,
            Kind: page.Kind,
            Language: page.Language,
            Name: page.StudentName,
            Title: page.ThesisTitle,
            ClockwiseDegrees: page.Condition.ClockwiseDegrees,
            IsNoisy: page.Condition.IsNoisy,
            Owner: page.Owner?.Name,
            Candidates: [.. page.Candidates.Select(x => x.Name)],
            DuplicateOf: page.DuplicateOfIndex + 1);
    }

    private static ExpectedPackage CreateExpected(Cohort cohort, Person student)
    {
        var thesisPdf = cohort.ThesisPdfs.SingleOrDefault(x => x.Thesis.Student == student);
        var titlePageRo = FindPages(PageKind.TitlePage, PageLanguage.Ro);
        var aviz = FindPages(PageKind.Aviz);
        var formular = FindPages(PageKind.Formular);
        var declaration = FindPages(PageKind.Declaration);

        var missing = new List<string>();
        AddIfMissing(thesisPdf is null, nameof(ExpectedPackage.ThesisPdf));
        AddIfMissing(titlePageRo is [], nameof(ExpectedPackage.TitlePageRo));
        AddIfMissing(aviz is [], nameof(ExpectedPackage.Aviz));
        AddIfMissing(formular is [], nameof(ExpectedPackage.Formular));
        AddIfMissing(declaration is [], nameof(ExpectedPackage.Declaration));

        return new(
            Student: student.Name,
            ThesisPdf: thesisPdf?.FileName,
            TitlePageRo: titlePageRo,
            TitlePageRu: FindPages(PageKind.TitlePage, PageLanguage.Ru),
            Aviz: aviz,
            Formular: formular,
            Declaration: declaration,
            Missing: missing);

        void AddIfMissing(bool isMissing, string propertyName)
        {
            if (isMissing)
            {
                missing.Add(JsonNamingPolicy.CamelCase.ConvertName(propertyName));
            }
        }

        PageReference[] FindPages(PageKind kind, PageLanguage? language = null)
        {
            var pages =
                from scan in cohort.Scans
                from page in scan.Pages.Select((x, i) => (Page: x, Number: i + 1))
                where page.Page.Owner == student
                where page.Page.Kind == kind
                where language is null || page.Page.Language == language
                select new PageReference(scan.FileName, page.Number);
            return [.. pages];
        }
    }
}
