using FactsLibTrial.Pipeline;
using MockCohort;

namespace FactsLibTrial.Cohort;

/// <summary>Compares the facts with what the generator says is on each page.</summary>
public static class ExpectedResult
{
    /// <summary>Returns a line for each difference.</summary>
    public static async Task<string[]> FindDifferences(
        Database database,
        Manifest manifest,
        CancellationToken cancellationToken)
    {
        var students = await database.ReadCurrent<Student>(cancellationToken);
        var names = students.ToDictionary(x => x.Id, x => x.Name);
        var expected = GetExpected(manifest).ToHashSet();
        var actual = new HashSet<string>();
        foreach (var page in await database.ReadCurrent<PageContent>(cancellationToken))
        {
            actual.Add($"{page.Page.Pdf} page {page.Page.Number} is {page.Kind}");
        }
        foreach (var owner in await database.ReadCurrent<PageOwner>(cancellationToken))
        {
            actual.Add($"{owner.Page.Pdf} page {owner.Page.Number} is of {names[owner.Student]}");
        }
        foreach (var owner in await database.ReadCurrent<ThesisOwner>(cancellationToken))
        {
            actual.Add($"{owner.Thesis} is of {names[owner.Student]}");
        }
        foreach (var completeness in await database.ReadCurrent<Completeness>(cancellationToken))
        {
            actual.Add($"{names[completeness.Student]} misses '{completeness.Missing}'");
        }
        return
        [
            .. expected.Except(actual).Order().Select(x => $"Expected: {x}"),
            .. actual.Except(expected).Order().Select(x => $"Actual: {x}"),
        ];
    }

    private static IEnumerable<string> GetExpected(Manifest manifest)
    {
        foreach (var scan in manifest.Scans)
        {
            foreach (var page in scan.Pages)
            {
                yield return $"{scan.File} page {page.Number} is {GetKind(page)}";
                if (page.Owner is not null)
                {
                    yield return $"{scan.File} page {page.Number} is of {page.Owner}";
                }
            }
        }
        foreach (var thesis in manifest.ThesisPdfs)
        {
            yield return $"{thesis.File} is of {thesis.Owner}";
        }
        foreach (var student in manifest.Expected)
        {
            var missing = student.Missing.Select(x => x switch
            {
                "thesisPdf" => "Thesis",
                "titlePageRo" => nameof(FormKind.TitlePageRo),
                "aviz" => nameof(FormKind.Aviz),
                "formular" => nameof(FormKind.Formular),
                "declaration" => nameof(FormKind.Declaration),
                _ => throw new ArgumentException($"Unexpected document {x}.", nameof(manifest)),
            });
            yield return $"{student.Student} misses '{string.Join(", ", missing)}'";
        }
    }

    private static FormKind GetKind(Manifest.PageEntry page)
    {
        return (page.Kind, page.Language) switch
        {
            (MockCohort.Plan.PageKind.Useless, _) => FormKind.None,
            (MockCohort.Plan.PageKind.TitlePage, MockCohort.Plan.PageLanguage.Ro) => FormKind.TitlePageRo,
            (MockCohort.Plan.PageKind.TitlePage, MockCohort.Plan.PageLanguage.Ru) => FormKind.TitlePageRu,
            (MockCohort.Plan.PageKind.Aviz, _) => FormKind.Aviz,
            (MockCohort.Plan.PageKind.Formular, _) => FormKind.Formular,
            (MockCohort.Plan.PageKind.Declaration, _) => FormKind.Declaration,
            _ => throw new ArgumentException($"Unexpected {page.Kind} in {page.Language}.", nameof(page)),
        };
    }
}
