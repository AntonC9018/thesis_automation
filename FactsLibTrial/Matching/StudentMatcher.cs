namespace FactsLibTrial.Matching;

public readonly record struct StudentName(Guid Student, string Name);

public sealed class StudentMatcher
{
    private readonly (Guid Student, string[] Words)[] _names;

    /// <param name="names">
    /// A student can have several, such as one in Romanian and one in Russian.
    /// </param>
    public StudentMatcher(IEnumerable<StudentName> names)
    {
        _names = [.. names.Select(x => (x.Student, TextForm.ToWords(x.Name)))];
    }

    /// <summary>Returns null if nobody or more than one student fits.</summary>
    public Guid? Find(string name)
    {
        var words = TextForm.ToWords(name);
        return FindOnly(x => x.ToHashSet().SetEquals(words))
            ?? FindOnly(x => IsSimilar(x, words));
    }

    private Guid? FindOnly(Func<string[], bool> fits)
    {
        var students = _names
            .Where(x => fits(x.Words))
            .Select(x => x.Student)
            .Distinct()
            .ToArray();
        return students is [var student] ? student : null;
    }

    /// <summary>One of the names may leave out a part, such as the patronymic.</summary>
    private static bool IsSimilar(string[] a, string[] b)
    {
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        if (shorter.Length < 2)
        {
            return false;
        }
        var free = longer.ToList();
        foreach (var word in shorter)
        {
            var found = free
                .Where(x => IsSimilar(word, x))
                .MinBy(x => TextForm.EditDistance(word, x));
            if (found is null)
            {
                return false;
            }
            free.Remove(found);
        }
        return true;
    }

    private static bool IsSimilar(string a, string b)
    {
        // Short words have to be equal, since one wrong letter can make another name.
        var maxDistance = Math.Min(a.Length, b.Length) / 5;
        return TextForm.EditDistance(a, b) <= maxDistance;
    }
}
