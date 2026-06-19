using ScheduleLib.Theses.Parsing;
using ThesisReview;

public readonly record struct LocalStudentId(int Value);

public sealed class StudentPackageCollection
{
    private readonly List<ScannedThesisDocumentsZipState> _students = new();

    public int Count => _students.Count;

    public ScannedThesisDocumentsZipState this[LocalStudentId id] => _students[id.Value];

    public LocalStudentId Add(ScannedThesisDocumentsZipState student)
    {
        var id = new LocalStudentId(_students.Count);
        _students.Add(student);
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

    public IEnumerable<ScannedThesisDocumentsZipState> Values => _students;

    public static StudentPackageCollection Create(IEnumerable<Thesis> theses)
    {
        var result = new StudentPackageCollection();
        foreach (var thesis in theses)
        {
            result.Add(new(thesis));
        }

        return result;
    }
}
