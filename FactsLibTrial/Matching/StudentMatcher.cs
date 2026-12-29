namespace FactsLibTrial.Matching;

public readonly record struct StudentName(Guid Student, string Name);

/// <summary>Finds the student whom a document belongs to by the name on it.</summary>
public sealed class StudentMatcher
{
    // The limits of the old code (ADR 0003).
    private const double MinScore = 82;
    private const double MinLead = 8;

    private readonly (Guid Student, string[] Words)[] _names;

    /// <param name="names">
    /// A student can have several, such as one in Romanian and one in Russian.
    /// </param>
    public StudentMatcher(IEnumerable<StudentName> names)
    {
        _names = [.. names.Select(x => (x.Student, TextForm.ToWords(x.Name)))];
    }

    /// <summary>Returns null unless one student fits clearly.</summary>
    public Guid? Find(string name)
    {
        var words = TextForm.ToWords(name);
        var best = _names
            .GroupBy(x => x.Student)
            .Select(x => (Student: x.Key, Score: x.Max(y => NameScore.Compute(words, y.Words))))
            .OrderByDescending(x => x.Score)
            .Take(2)
            .ToArray();
        return best switch
        {
            [] => null,
            [var first, ..] when first.Score < MinScore => null,
            [var first, var second] when first.Score - second.Score < MinLead => null,
            [var first, ..] => first.Student,
        };
    }
}
