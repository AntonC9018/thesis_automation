namespace FactsLibTrial.Matching;

/// <summary>Says from 0 to 100 how well two names fit, like the old code does.</summary>
public static class NameScore
{
    public static double Compute(string[] a, string[] b)
    {
        if (a.Length < 2 || b.Length < 2)
        {
            return 0;
        }
        if (a.ToHashSet().SetEquals(b))
        {
            return 100;
        }
        if (IsSubset(a, b, minSimilarity: 1) || IsSubset(b, a, minSimilarity: 1))
        {
            return 90;
        }
        if (IsSubset(a, b, minSimilarity: 0.84) || IsSubset(b, a, minSimilarity: 0.84))
        {
            return 86;
        }
        return 0;
    }

    private static bool IsSubset(string[] words, string[] others, double minSimilarity)
    {
        var free = others.ToList();
        foreach (var word in words)
        {
            var best = free
                .Select(x => (Word: x, Similarity: ComputeSimilarity(word, x)))
                .DefaultIfEmpty()
                .MaxBy(x => x.Similarity);
            if (best.Word is null || best.Similarity < minSimilarity)
            {
                return false;
            }
            free.Remove(best.Word);
        }
        return true;
    }

    /// <summary>Short words have to be equal, since one wrong letter can make another name.</summary>
    private static double ComputeSimilarity(string a, string b)
    {
        if (a == b)
        {
            return 1;
        }
        var length = Math.Min(a.Length, b.Length);
        if (length < 5)
        {
            return 0;
        }
        return TextForm.EditDistance(a, b) switch
        {
            1 => 0.92,
            2 when length >= 7 => 0.84,
            _ => 0,
        };
    }
}
