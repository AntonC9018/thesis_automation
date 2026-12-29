using System.Diagnostics;
using FactsLibTrial.Pipeline;

namespace FactsLibTrial.Matching;

/// <summary>One line of the list of theses, without the id that the app gives to the student.</summary>
public readonly record struct StudentRow(
    string Name,
    string Group,
    string Supervisor,
    string TitleRo,
    string TitleRu);

/// <param name="Students">All rows with their ids, new or old.</param>
/// <param name="Ambiguous">New students who may be one of the current ones, for the user to see.</param>
public readonly record struct StudentImportResult(
    Student[] Students,
    Student[] Ambiguous);

/// <summary>Finds the current student of each row, so that a corrected name keeps the student (ADR 0002).</summary>
public static class StudentImport
{
    public static StudentImportResult Match(StudentRow[] rows, Student[] current)
    {
        var ids = new Guid?[rows.Length];
        var free = current.ToHashSet();
        MatchBy(x => (x.Name, x.Group), x => (x.Name, x.Group));
        MatchBy(x => x.TitleRo, x => x.TitleRo);
        MatchBy(x => TextForm.ToComparable(x.Name), x => TextForm.ToComparable(x.Name));

        var ambiguousNames = free
            .Select(x => TextForm.ToComparable(x.Name))
            .ToHashSet();
        var students = new Student[rows.Length];
        var ambiguous = new List<Student>();
        foreach (var (i, row) in rows.Index())
        {
            students[i] = new(
                Id: ids[i] ?? Guid.CreateVersion7(),
                Name: row.Name,
                Group: row.Group,
                Supervisor: row.Supervisor,
                TitleRo: row.TitleRo,
                TitleRu: row.TitleRu);
            if (ids[i] is null && ambiguousNames.Contains(TextForm.ToComparable(row.Name)))
            {
                ambiguous.Add(students[i]);
            }
        }
        Debug.Assert(students.Select(x => x.Id).Distinct().Count() == students.Length);
        return new(students, [.. ambiguous]);

        // Counts only if exactly one row and one student have the value.
        void MatchBy<T>(Func<StudentRow, T> ofRow, Func<Student, T> ofStudent) where T : notnull
        {
            var studentsByValue = free.ToLookup(ofStudent);
            var rowsByValue = rows.Index()
                .Where(x => ids[x.Index] is null)
                .ToLookup(x => ofRow(x.Item), x => x.Index);
            foreach (var group in rowsByValue)
            {
                if (group.ToArray() is [var row] && studentsByValue[group.Key].ToArray() is [var student])
                {
                    ids[row] = student.Id;
                    free.Remove(student);
                }
            }
        }
    }
}
