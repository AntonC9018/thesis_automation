using FactsLibTrial.Pipeline;

namespace FactsLibTrial.Matching;

/// <summary>Finds the student whom a document belongs to by what is printed on it.</summary>
public sealed class StudentMatcher
{
    // The limits of the old code (ADR 0003).
    private const double MinScore = 82;
    private const double MinLead = 8;

    private readonly record struct Candidate(
        Guid Id,
        string[] Name,
        string TitleRu);

    private readonly Candidate[] _candidates;

    public StudentMatcher(IEnumerable<Student> students)
    {
        _candidates =
        [
            .. students.Select(x => new Candidate(
                Id: x.Id,
                Name: TextForm.ToWords(x.Name),
                TitleRu: ToOneLine(x.TitleRu))),
        ];
    }

    /// <summary>
    /// Returns null unless one student fits clearly. The list has names only in Romanian, so a
    /// document in Russian is matched by the title of the thesis.
    /// </summary>
    public Guid? Find(string name, string? title)
    {
        if (!name.Any(TextForm.IsCyrillic))
        {
            return FindByName(name);
        }
        return title is null ? null : FindByRussianTitle(title);
    }

    public Guid? FindByName(string name)
    {
        var words = TextForm.ToWords(name);
        return FindClear(x => NameScore.Compute(words, x.Name));
    }

    private Guid? FindByRussianTitle(string title)
    {
        var line = ToOneLine(title);
        return FindClear(x =>
        {
            var length = Math.Max(line.Length, x.TitleRu.Length);
            return 100.0 * (length - TextForm.EditDistance(line, x.TitleRu)) / length;
        });
    }

    private Guid? FindClear(Func<Candidate, double> computeScore)
    {
        var best = _candidates
            .Select(x => (x.Id, Score: computeScore(x)))
            .OrderByDescending(x => x.Score)
            .Take(2)
            .ToArray();
        return best switch
        {
            [] => null,
            [var first, ..] when first.Score < MinScore => null,
            [var first, var second] when first.Score - second.Score < MinLead => null,
            [var first, ..] => first.Id,
        };
    }

    private static string ToOneLine(string title)
    {
        return string.Join(' ', TextForm.ToWords(title));
    }
}
