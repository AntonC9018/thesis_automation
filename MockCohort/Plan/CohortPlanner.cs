using System.Collections.Immutable;
using System.Diagnostics;

namespace MockCohort.Plan;

public readonly record struct CohortOptions(
    int Seed,
    int Year,
    int StudentCount);

/// <summary>
/// Decides what is in the cohort. The first students get the awkward cases, the rest are ordinary.
/// </summary>
public sealed class CohortPlanner
{
    private const int StudentsPerGroup = 12;

    /// <summary>One for each case, and some ordinary ones.</summary>
    public const int MinStudentCount = 14;

    /// <summary>Year theses need names too.</summary>
    public static int MaxStudentCount => MockNames.MaxStudentCount / 2;

    private static readonly StudyProgram Bachelor = new(
        GroupPrefix: "IA",
        Code: "0613.5",
        NameRo: "Informatică aplicată",
        NameRu: "Прикладная информатика");

    private static readonly StudyProgram Master = new(
        GroupPrefix: "SD",
        Code: "0613.2",
        NameRo: "Știința datelor",
        NameRu: "Наука о данных");

    // The surname is used by nobody else, so "Ariciuc Ion" fits exactly these two.
    private static readonly Person AmbiguousFirst = new(
        "Ariciuc",
        "Ion-Andrei",
        "Аричук",
        "Ион-Андрей");
    private static readonly Person AmbiguousSecond = new(
        "Ariciuc",
        "Ion-Vasile",
        "Аричук",
        "Ион-Василе");
    private const string AmbiguousName = "Ariciuc Ion";

    private readonly CohortOptions _options;

    private CohortPlanner(CohortOptions options)
    {
        Debug.Assert(options.StudentCount >= MinStudentCount);
        Debug.Assert(options.StudentCount <= MaxStudentCount);
        _options = options;
    }

    private readonly record struct ScanPlan(
        ScanCase Case,
        ImmutableArray<ScannedPage> Pages);

    public static Cohort Plan(CohortOptions options)
    {
        return new CohortPlanner(options).Plan();
    }

    private Cohort Plan()
    {
        var yearThesisCount = _options.StudentCount / 2;
        var people = MockNames.CreateStudents(
            CreateRandom("students"),
            _options.StudentCount + yearThesisCount);
        people[0] = AmbiguousFirst;
        people[1] = AmbiguousSecond;

        var packaged = people
            .Take(_options.StudentCount)
            .Select(CreatePackagedThesis)
            .ToArray();
        var yearTheses = people
            .Skip(_options.StudentCount)
            .Append(null)
            .Select((x, i) => CreateThesis(x, i, ThesisType.An, yearsBeforeDefense: 1, "year"));

        var students = new Queue<Thesis>(packaged);
        var scans = PlanAwkwardScans(students, out var withoutPdf);
        foreach (var thesis in students)
        {
            scans.Add(PlanOrdinaryScan(thesis));
        }

        var scanFiles = CreateRandom("scan order")
            .Shuffle(scans)
            .Select((x, i) => new Scan(
                FileName: $"scan_{i + 1:000}.pdf",
                Case: x.Case,
                Pages: x.Pages));
        var thesisPdfs = CreateRandom("thesis order")
            .Shuffle(packaged.Where(x => x != withoutPdf))
            .Select((x, i) => new ThesisPdf($"teza_{i + 1:000}.pdf", x));

        return new()
        {
            Seed = _options.Seed,
            Year = _options.Year,
            Theses = [.. yearTheses.Concat(packaged).OrderBy(x => x.Type)],
            ThesisPdfs = [.. thesisPdfs],
            Scans = [.. scanFiles],
            LastYearTheses = PlanLastYear(),
        };
    }

    private DeterministicRandom CreateRandom(string scope)
    {
        return DeterministicRandom.Create(_options.Seed, scope);
    }

    private ImmutableArray<Thesis> PlanLastYear()
    {
        var people = MockNames.CreateStudents(
            CreateRandom("last year's students"),
            _options.StudentCount);
        var types = Enum.GetValues<ThesisType>();
        var theses = people.Select((x, i) => CreateThesis(
            student: x,
            index: i / types.Length,
            type: types[i % types.Length],
            yearsBeforeDefense: types[i % types.Length] == ThesisType.An ? 0 : -1,
            scope: "last year"));
        return [.. theses.OrderBy(x => x.Type)];
    }

    private Thesis CreatePackagedThesis(Person student, int index)
    {
        var type = index % 5 == 4 ? ThesisType.Master : ThesisType.Licenta;
        return CreateThesis(student, index, type, yearsBeforeDefense: 0, "packaged");
    }

    private Thesis CreateThesis(
        Person? student,
        int index,
        ThesisType type,
        int yearsBeforeDefense,
        string scope)
    {
        var random = CreateRandom($"{scope} thesis {index} {type}");
        var program = type == ThesisType.Master ? Master : Bachelor;
        var studyYears = type == ThesisType.Master ? 2 : 3;
        var admissionYear = _options.Year + yearsBeforeDefense - studyYears;
        var groupNumber = index / StudentsPerGroup + 1;
        return new()
        {
            Type = type,
            Student = student,
            Supervisor = random.Pick(MockNames.Supervisors),
            Program = program,
            Group = $"{program.GroupPrefix}{admissionYear % 100:00}{groupNumber:00}",
            Title = MockTopics.Create(random),
        };
    }

    private static List<ScanPlan> PlanAwkwardScans(
        Queue<Thesis> students,
        out Thesis withoutPdf)
    {
        var ret = new List<ScanPlan>();

        // Neither has another declaration, so nothing tells whose the ambiguous one is.
        var ambiguousFirst = students.Dequeue();
        var ambiguousSecond = students.Dequeue();
        foreach (var thesis in (Thesis[]) [ambiguousFirst, ambiguousSecond])
        {
            Add(ScanCase.Plain, TitlePage(thesis), Aviz(thesis), Formular(thesis));
        }
        Add(
            ScanCase.AmbiguousName,
            Declaration(ambiguousFirst) with
            {
                StudentName = AmbiguousName,
                ThesisTitle = null,
                Owner = null,
                Candidates = [ambiguousFirst.Student!, ambiguousSecond.Student!],
            });

        var russian = students.Dequeue();
        Add(
            ScanCase.Russian,
            TitlePage(russian),
            TitlePage(russian, PageLanguage.Ru),
            Aviz(russian, PageLanguage.Ru),
            Formular(russian),
            Declaration(russian));

        var rotated = students.Dequeue();
        Add(
            ScanCase.Rotated,
            Rotate(TitlePage(rotated), clockwiseDegrees: 90),
            Rotate(Aviz(rotated), clockwiseDegrees: 180),
            Rotate(Formular(rotated), clockwiseDegrees: 270),
            Declaration(rotated));

        var noisy = students.Dequeue();
        Add(
            ScanCase.Noisy,
            MakeNoisy(TitlePage(noisy)),
            MakeNoisy(Aviz(noisy)),
            MakeNoisy(Formular(noisy)),
            MakeNoisy(Declaration(noisy)));

        var incomplete = students.Dequeue();
        Add(
            ScanCase.MissingPage,
            TitlePage(incomplete),
            Aviz(incomplete),
            Declaration(incomplete));

        var repeated = students.Dequeue();
        Add(
            ScanCase.DuplicatePage,
            TitlePage(repeated),
            Aviz(repeated),
            Formular(repeated),
            Aviz(repeated) with
            {
                DuplicateOfIndex = 1,
            },
            Declaration(repeated));

        // A student hands in one page of each kind, and the pages of a student are next to each other.
        // Only with both rules and the whole scan does each nameless page have one possible owner.
        var first = students.Dequeue();
        var second = students.Dequeue();
        var third = students.Dequeue();
        Add(
            ScanCase.SeveralStudents,
            Aviz(first),
            TitlePage(first),
            Formular(first),
            WithoutName(Declaration(first)),
            BlankPage(),
            WithoutName(Declaration(second)),
            Aviz(second),
            TitlePage(second),
            WithoutName(Formular(second)),
            TitlePage(third),
            Aviz(third),
            Formular(third),
            Declaration(third));

        withoutPdf = students.Peek();
        return ret;

        void Add(ScanCase scanCase, params ImmutableArray<ScannedPage> pages)
        {
            ret.Add(new(scanCase, pages));
        }
    }

    private ScanPlan PlanOrdinaryScan(Thesis thesis)
    {
        var random = CreateRandom($"scan of {thesis.Student!.Name}");
        var isRussian = random.Next(4) == 0;
        var pages = new List<ScannedPage>
        {
            TitlePage(thesis),
            Aviz(thesis, isRussian ? PageLanguage.Ru : PageLanguage.Ro),
            Formular(thesis),
            Declaration(thesis),
        };
        if (isRussian)
        {
            pages.Add(TitlePage(thesis, PageLanguage.Ru));
        }
        return new(
            Case: isRussian ? ScanCase.Russian : ScanCase.Plain,
            Pages: [.. random.Shuffle(pages)]);
    }

    private static ScannedPage TitlePage(Thesis thesis, PageLanguage language = PageLanguage.Ro)
    {
        return CreatePage(PageKind.TitlePage, thesis, language);
    }

    private static ScannedPage Aviz(Thesis thesis, PageLanguage language = PageLanguage.Ro)
    {
        return CreatePage(PageKind.Aviz, thesis, language);
    }

    private static ScannedPage Formular(Thesis thesis)
    {
        return CreatePage(PageKind.Formular, thesis, PageLanguage.Ro);
    }

    private static ScannedPage Declaration(Thesis thesis)
    {
        return CreatePage(PageKind.Declaration, thesis, PageLanguage.Ro);
    }

    private static ScannedPage CreatePage(
        PageKind kind,
        Thesis thesis,
        PageLanguage language)
    {
        return new()
        {
            Kind = kind,
            Language = language,
            StudentName = thesis.Student!.GetName(language),
            ThesisTitle = thesis.Title.Get(language),
            Thesis = thesis,
            Owner = thesis.Student,
        };
    }

    private static ScannedPage BlankPage()
    {
        return new()
        {
            Kind = PageKind.Useless,
            Language = null,
            StudentName = null,
            ThesisTitle = null,
            Thesis = null,
            Owner = null,
        };
    }

    /// <summary>The title would give the student away, so it is left empty too.</summary>
    private static ScannedPage WithoutName(ScannedPage page)
    {
        return page with
        {
            StudentName = null,
            ThesisTitle = null,
        };
    }

    private static ScannedPage Rotate(ScannedPage page, int clockwiseDegrees)
    {
        return page with
        {
            Condition = page.Condition with
            {
                ClockwiseDegrees = clockwiseDegrees,
            },
        };
    }

    private static ScannedPage MakeNoisy(ScannedPage page)
    {
        return page with
        {
            Condition = page.Condition with
            {
                IsNoisy = true,
            },
        };
    }
}
