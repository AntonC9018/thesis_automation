using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib;
using ScheduleLib.Helper;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;

namespace ThesisReview;

public sealed class ThesisWorkbookSettings
{
    public string Path { get; set; } = "data/theses.xlsx";
}

public readonly record struct LocalStudentId(int Value)
{
    public bool HasValue => Value >= 0;
    public static LocalStudentId Null => new(-1);
}

public readonly record struct LocalTeacherId(int Value);

public readonly record struct LocalThesisId(int Value)
{
    public bool HasValue => Value >= 0;
    public static LocalThesisId Null => new(-1);
}

public readonly record struct PackageId(int Value);

public sealed class LocalStudent(Name name)
{
    public Name Name { get; } = name;
    public List<string> LatinAliases { get; } = [name.ToString()];
    public List<string> CyrillicAliases { get; } = [];

    public void AddAliasesFromTitlePages(TitlePages titlePages)
    {
        AddAliasFromTitlePage(titlePages[WrittenThesisLanguage.Ro]);
        AddAliasFromTitlePage(titlePages[WrittenThesisLanguage.Ru]);
    }

    private void AddAliasFromTitlePage(ThesisTitlePageData? page)
    {
        if (page?.Author == null)
        {
            return;
        }

        var target = NameNormalizer.ContainsCyrillic(page.Author)
            ? CyrillicAliases
            : LatinAliases;
        if (!target.Any(x => IgnoreDiacriticsAndCaseComparer.Instance.Equals(x, page.Author)))
        {
            target.Add(page.Author);
        }
    }
}

public sealed class LocalTeacher(Name name)
{
    public Name Name { get; } = name;
    public string DisplayName => Name.ToString();
}

public sealed class LocalThesis(
    LocalStudentId studentId,
    LocalTeacherId teacherId,
    string groupName,
    OneForEachEnumMemberArray<ThesisNameLanguage, string?> thesisNames)
{
    public LocalStudentId StudentId { get; } = studentId;
    public LocalTeacherId TeacherId { get; } = teacherId;
    public string GroupName { get; } = groupName;
    public OneForEachEnumMemberArray<ThesisNameLanguage, string?> ThesisNames { get; } = thesisNames;
}

public sealed class ThesisWorkbookDomain
{
    public LocalStudentCollection Students { get; } = new();
    public LocalTeacherCollection Teachers { get; } = new();
    public LocalThesisCollection Theses { get; } = new();

    public static ThesisWorkbookDomain Create(IEnumerable<Thesis> theses)
    {
        var result = new ThesisWorkbookDomain();
        foreach (var thesis in theses)
        {
            var studentId = result.Students.GetOrAdd(thesis.StudentName);
            var teacherId = result.Teachers.GetOrAdd(thesis.TeacherName);
            result.Theses.Add(new(
                studentId: studentId,
                teacherId: teacherId,
                groupName: thesis.GroupName,
                thesisNames: thesis.ThesisNames));
        }

        return result;
    }
}

public sealed class LocalStudentCollection
{
    private readonly List<LocalStudent> _students = new();
    private readonly Dictionary<NameKey, LocalStudentId> _studentByName = new();

    public int Count => _students.Count;

    public LocalStudent this[LocalStudentId id]
    {
        get
        {
            Debug.Assert(id.Value >= 0);
            Debug.Assert(id.Value < _students.Count);
            return _students[id.Value];
        }
    }

    public LocalStudentId GetOrAdd(Name name)
    {
        var key = NameKey.Create(name);
        if (_studentByName.TryGetValue(key, out var existingId))
        {
            return existingId;
        }

        var id = new LocalStudentId(_students.Count);
        _students.Add(new(name));
        _studentByName.Add(key, id);
        return id;
    }

    public IEnumerable<LocalStudentId> Ids
    {
        get
        {
            for (var i = 0; i < _students.Count; i++)
            {
                yield return new(i);
            }
        }
    }
    public IEnumerable<LocalStudent> Values => _students;
}

public sealed class LocalTeacherCollection
{
    private readonly List<LocalTeacher> _teachers = new();
    private readonly Dictionary<NameKey, LocalTeacherId> _teacherByName = new();

    public int Count => _teachers.Count;

    public LocalTeacher this[LocalTeacherId id]
    {
        get
        {
            Debug.Assert(id.Value >= 0);
            Debug.Assert(id.Value < _teachers.Count);
            return _teachers[id.Value];
        }
    }

    public LocalTeacherId GetOrAdd(Name name)
    {
        var key = NameKey.Create(name);
        if (_teacherByName.TryGetValue(key, out var existingId))
        {
            return existingId;
        }

        var id = new LocalTeacherId(_teachers.Count);
        _teachers.Add(new(name));
        _teacherByName.Add(key, id);
        return id;
    }
}

public readonly struct StudentTheses(List<LocalThesisId>? _values)
{
    public bool IsSingle => _values?.Count == 1;
    public LocalThesisId GetSingle() => 
        _values?.Single() ?? throw new InvalidOperationException("More than 1");
    public int Count => _values?.Count ?? 0;
    public LocalThesisId[] ToArray() => _values?.ToArray() ?? [];
}

public sealed class LocalThesisCollection
{
    private readonly List<LocalThesis> _theses = new();
    private readonly Dictionary<LocalStudentId, List<LocalThesisId>> _thesesByStudent = new();

    public int Count => _theses.Count;

    public LocalThesis this[LocalThesisId id]
    {
        get
        {
            Debug.Assert(id.Value >= 0);
            Debug.Assert(id.Value < _theses.Count);
            return _theses[id.Value];
        }
    }

    public LocalThesisId Add(LocalThesis thesis)
    {
        var id = new LocalThesisId(_theses.Count);
        _theses.Add(thesis);
        if (!_thesesByStudent.TryGetValue(thesis.StudentId, out var thesisIds))
        {
            thesisIds = [];
            _thesesByStudent.Add(thesis.StudentId, thesisIds);
        }
        thesisIds.Add(id);
        return id;
    }

    public IEnumerable<LocalThesisId> Ids
    {
        get
        {
            for (var i = 0; i < _theses.Count; i++)
            {
                yield return new(i);
            }
        }
    }

    public StudentTheses FindByStudent(LocalStudentId studentId)
    {
        return new(_thesesByStudent.TryGetValue(studentId, out var thesisIds)
            ? thesisIds
            : null);
    }
}

public sealed class PackageCollection
{
    private readonly List<ScannedThesisDocumentsPackage> _packages = new();

    public int Count => _packages.Count;

    public ScannedThesisDocumentsPackage this[PackageId id]
    {
        get
        {
            Debug.Assert(id.Value >= 0);
            Debug.Assert(id.Value < _packages.Count);
            return _packages[id.Value];
        }
    }

    public PackageId Add(ScannedThesisDocumentsPackage package)
    {
        var id = new PackageId(_packages.Count);
        _packages.Add(package);
        return id;
    }

    internal static PackageCollectionBuilder CreateBuilder(TaskExecutionContext context)
    {
        return new(context);
    }

    public IEnumerable<PackageId> Ids
    {
        get
        {
            for (var i = 0; i < _packages.Count; i++)
            {
                yield return new(i);
            }
        }
    }
}

public sealed class PackageCollectionBuilder(
    TaskExecutionContext _context) : IDisposable
{
    public void AddThesisPdfs(IEnumerable<ThesisAssignment> assignments)
    {
        _ = _context;
        _ = assignments;
    }

    public void AddScannedImages(IEnumerable<ThesisAssignment> assignments)
    {
        _ = _context;
        _ = assignments;
    }

    public ValueTask<PackageCollection> Build()
    {
        // TODO: Load manual assignments of theses that are referenced to any document that's going to end up in the package
        // TODO: Load assignments for any document that is linked to the theses that need updating (ones that are listed among the images and theses pdfs)
        // TODO: Load latest classification data / manual classification data.
        // TODO: Make sure packages that need to be regenerated are marked as dirty.
        // TODO: Build up the packages.
        return new();
    }

    public void Dispose()
    {
        throw new NotImplementedException();
    }
}

public readonly record struct ThesisPdfInfo(
    DocumentId DocumentId,
    TitlePages TitlePages);

public sealed class ThesisDocumentAssignments
{
    private readonly Dictionary<LocalThesisId, ThesisPdfInfo> _originalThesisPdfByThesis = new();
    private readonly Dictionary<LocalThesisId, List<ClassifiedPageInfo>> _scannedPagesByThesis = new();
    private readonly HashSet<LocalThesisId> _assignedThesisIds = new();

    public bool TryGetOriginalThesisPdf(
        LocalThesisId thesisId,
        out ThesisPdfInfo info)
    {
        return _originalThesisPdfByThesis.TryGetValue(thesisId, out info);
    }

    public void AssignOriginalThesisPdf(
        LocalThesisId thesisId,
        ThesisPdfInfo info)
    {
        if (_originalThesisPdfByThesis.TryGetValue(thesisId, out var existing))
        {
            Debug.Assert(existing.DocumentId == info.DocumentId);
        }
        _assignedThesisIds.Add(thesisId);
        _originalThesisPdfByThesis[thesisId] = Copy(info);
    }

    public void AssignScannedPage(
        LocalThesisId thesisId,
        ClassifiedPageInfo page)
    {
        if (!_scannedPagesByThesis.TryGetValue(thesisId, out var pages))
        {
            pages = [];
            _scannedPagesByThesis.Add(thesisId, pages);
        }

        _assignedThesisIds.Add(thesisId);
        pages.Add(page);
    }

    public IReadOnlyList<ClassifiedPageInfo> GetScannedPages(LocalThesisId thesisId)
    {
        return _scannedPagesByThesis.TryGetValue(thesisId, out var pages)
            ? pages
            : [];
    }

    public IEnumerable<LocalThesisId> GetAssignedThesisIds()
    {
        return _assignedThesisIds.OrderBy(x => x.Value);
    }

    private static ThesisPdfInfo Copy(ThesisPdfInfo info)
    {
        var copiedTitlePages = new TitlePages();
        copiedTitlePages.CopyFrom(info.TitlePages);
        return info with
        {
            TitlePages = copiedTitlePages,
        };
    }
}

internal readonly record struct NameKey(
    NameScript Script,
    string Ordered)
{
    public static NameKey Create(Name name)
    {
        var normalized = NameNormalizer.Normalize(name.ToString());
        Debug.Assert(normalized.Ordered.Length > 0);
        return new(
            Script: normalized.Script,
            Ordered: normalized.Ordered);
    }
}
