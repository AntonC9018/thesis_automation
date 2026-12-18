using System.Collections.Immutable;
using MockCohort.Plan;

namespace MockCohort.Tests;

public sealed class CohortPlannerTests
{
    private static readonly PageKind[] StudentPageKinds =
    [
        PageKind.TitlePage,
        PageKind.Aviz,
        PageKind.Formular,
        PageKind.Declaration,
    ];

    public static TheoryData<int, int> SeedsAndStudentCounts => new()
    {
        { 1, CohortPlanner.MinStudentCount },
        { 1, 16 },
        { 2, 16 },
        { 3, 300 },
        { 4, CohortPlanner.MaxStudentCount },
    };

    [Theory]
    [MemberData(nameof(SeedsAndStudentCounts))]
    public void HasEachCaseAndUniqueNames(int seed, int studentCount)
    {
        var cohort = Plan(seed, studentCount);

        Assert.Equal(expected: studentCount, actual: cohort.PackagedTheses.Count());
        var names = cohort.Theses
            .Where(x => x.Student is not null)
            .Select(x => x.Student!.Name)
            .ToArray();
        Assert.Distinct(names);
        Assert.Contains(cohort.Theses, x => x.Student is null);

        var cases = cohort.Scans.Select(x => x.Case).ToHashSet();
        Assert.Equal(expected: Enum.GetValues<ScanCase>().ToHashSet(), actual: cases);
    }

    [Theory]
    [MemberData(nameof(SeedsAndStudentCounts))]
    public void OnlyAwkwardCasesMissSomething(int seed, int studentCount)
    {
        var manifest = Manifest.Create(Plan(seed, studentCount));

        var missing = manifest.Expected
            .SelectMany(x => x.Missing)
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            expected: ["declaration", "declaration", "formular", "thesisPdf"],
            actual: missing);
    }

    [Theory]
    [MemberData(nameof(SeedsAndStudentCounts))]
    public void AmbiguousNameFitsExactlyTheCandidates(int seed, int studentCount)
    {
        var cohort = Plan(seed, studentCount);

        var page = Assert.Single(cohort.Scans.Single(x => x.Case == ScanCase.AmbiguousName).Pages);
        Assert.Null(page.Owner);
        var fitting = cohort.Theses
            .Select(x => x.Student)
            .OfType<Person>()
            .Where(x => x.Name.StartsWith(page.StudentName!, StringComparison.Ordinal));
        Assert.Equal(expected: page.Candidates, actual: fitting);
        Assert.Equal(expected: 2, actual: page.Candidates.Length);
    }

    /// <summary>
    /// Tries every owner for every page without a name. The rules are that a student hands in
    /// one page of each kind and that the pages of a student are next to each other.
    /// </summary>
    [Fact]
    public void NamelessPagesHaveOnePossibleOwner()
    {
        var scan = Plan(seed: 1, studentCount: 16)
            .Scans
            .Single(x => x.Case == ScanCase.SeveralStudents);
        Assert.Contains(scan.Pages, x => x.Kind == PageKind.Useless);

        var pages = scan.Pages
            .Where(x => x.Kind != PageKind.Useless)
            .ToImmutableArray();
        var students = pages
            .Select(x => x.Owner!)
            .Distinct()
            .ToArray();
        Assert.Equal(expected: 3, actual: students.Length);
        Assert.Contains(students, student =>
            pages.First(x => x.Owner == student).Kind != PageKind.TitlePage);

        var namelessIndices = Enumerable.Range(0, pages.Length)
            .Where(i => pages[i].StudentName is null)
            .ToArray();
        Assert.Equal(expected: 3, actual: namelessIndices.Length);

        var printedOwners = pages.Select(x => x.StudentName is null ? null : x.Owner);
        var solution = Assert.Single(EnumerateOwners([.. printedOwners]).Where(IsPossible));
        Assert.Equal(expected: pages.Select(x => x.Owner), actual: solution);
        return;

        IEnumerable<ImmutableArray<Person?>> EnumerateOwners(ImmutableArray<Person?> owners)
        {
            var index = owners.IndexOf(null);
            if (index == -1)
            {
                return [owners];
            }
            return students.SelectMany(x => EnumerateOwners(owners.SetItem(index, x)));
        }

        bool IsPossible(ImmutableArray<Person?> owners)
        {
            var changeCount = owners.Zip(owners.Skip(1)).Count(x => x.First != x.Second);
            if (changeCount != students.Length - 1)
            {
                return false;
            }
            return students.All(student =>
            {
                var kinds = pages
                    .Where((_, i) => owners[i] == student)
                    .Select(x => x.Kind)
                    .Order();
                return kinds.SequenceEqual(StudentPageKinds.Order());
            });
        }
    }

    private static Cohort Plan(int seed, int studentCount)
    {
        return CohortPlanner.Plan(new(
            Seed: seed,
            Year: 2026,
            StudentCount: studentCount));
    }
}
