using ScheduleLib.Theses.Parsing;
using ThesisReview;

public readonly record struct LocalStudentId(int Value);

// TODO: This mixes up two things: the package and the students. These should be separated:
// LocalStudentCollection + PackageCollection
// Move properties pertaining to the student (like the aliases) out of the package.
public sealed class ScannedThesisDocumentsPackageCollection
{
    private readonly List<ScannedThesisDocumentsPackage> _packages = new();

    public int Count => _packages.Count;

    public ScannedThesisDocumentsPackage this[LocalStudentId id] => _packages[id.Value];

    public LocalStudentId Add(ScannedThesisDocumentsPackage student)
    {
        var id = new LocalStudentId(_packages.Count);
        _packages.Add(student);
        return id;
    }

    public IEnumerable<LocalStudentId> Students
    {
        get
        {
            for (var i = 0; i < _packages.Count; i++)
            {
                yield return new(i);
            }
        }
    }

    public IEnumerable<ScannedThesisDocumentsPackage> Values => _packages;

    public static ScannedThesisDocumentsPackageCollection Create(IEnumerable<Thesis> theses)
    {
        var result = new ScannedThesisDocumentsPackageCollection();
        foreach (var thesis in theses)
        {
            result.Add(new(thesis));
        }

        return result;
    }
}
