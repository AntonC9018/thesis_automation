using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Anton.Utilities;
using ScheduleLib.Parsing;

namespace ThesisReview;

public enum NameScript
{
    Latin,
    Cyrillic,
}

public readonly record struct NormalizedName(
    NameScript Script,
    string Ordered,
    string[] Tokens)
{
    public bool IsValid => Tokens.Length >= 2;

    public bool Equals(NormalizedName other)
    {
        return Ordered.Equals(other.Ordered);
    }

    public override int GetHashCode()
    {
        return Ordered.GetHashCode();
    }
}

public static class NameNormalizer
{
    public static bool ContainsCyrillic(string value)
    {
        return value.Any(c => c is >= '\u0400' and <= '\u052F');
    }

    // TODO: The name information is useful, actually, it should be preserved.
    public static NormalizedName Normalize(Name name)
    {
        var value = name.ToString();

        var script = ContainsCyrillic(value)
            ? NameScript.Cyrillic
            : NameScript.Latin;
        var input = script == NameScript.Latin
            ? DiacriticsHelper.RemoveDiacritics(value)
            : value;

        var builder = new StringBuilder(input.Length);
        var lastWasSeparator = true;
        foreach (var c in input.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetter(c))
            {
                builder.Append(char.ToUpperInvariant(c));
                lastWasSeparator = false;
                continue;
            }

            if (!lastWasSeparator)
            {
                builder.Append(' ');
                lastWasSeparator = true;
            }
        }

        var ordered = Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        var tokens = ordered.Length == 0
            ? []
            : ordered
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        return new(
            Script: script,
            Ordered: string.Join(' ', tokens),
            Tokens: tokens);
    }

    public static double Score(
        NormalizedName query,
        NormalizedName candidate)
    {
        if (query.Script != candidate.Script
            || !query.IsValid
            || !candidate.IsValid)
        {
            return 0;
        }

        if (query.Ordered == candidate.Ordered)
        {
            return 100;
        }

        if (TokenSetsEqual(query.Tokens, candidate.Tokens))
        {
            return 96;
        }

        if (IsTokenSubset(query.Tokens, candidate.Tokens, minimumTokenScore: 1))
        {
            return 90;
        }

        if (IsTokenSubset(candidate.Tokens, query.Tokens, minimumTokenScore: 1))
        {
            return 90;
        }

        if (IsTokenSubset(query.Tokens, candidate.Tokens, minimumTokenScore: 0.84))
        {
            return 86;
        }

        if (IsTokenSubset(candidate.Tokens, query.Tokens, minimumTokenScore: 0.84))
        {
            return 86;
        }

        var coverage = Math.Min(
            TokenCoverage(sourceTokens: query.Tokens, targetTokens: candidate.Tokens),
            TokenCoverage(sourceTokens: candidate.Tokens, targetTokens: query.Tokens));
        return coverage >= 0.84 ? coverage * 94 : 0;
    }

    private static bool TokenSetsEqual(
        string[] a,
        string[] b)
    {
        return a.Length == b.Length
               && a.ToHashSet(StringComparer.Ordinal).SetEquals(b);
    }

    private static bool IsTokenSubset(
        string[] subset,
        string[] fullSet,
        double minimumTokenScore)
    {
        var used = new bool[fullSet.Length];
        foreach (var token in subset)
        {
            var bestIndex = -1;
            var bestScore = 0d;
            for (var i = 0; i < fullSet.Length; i++)
            {
                if (used[i])
                {
                    continue;
                }

                var score = TokenSimilarity(token, fullSet[i]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0 || bestScore < minimumTokenScore)
            {
                return false;
            }

            used[bestIndex] = true;
        }

        return true;
    }

    private static double TokenCoverage(
        string[] sourceTokens,
        string[] targetTokens)
    {
        if (sourceTokens.Length == 0)
        {
            return 0;
        }

        var used = new bool[targetTokens.Length];
        var scoreSum = 0d;
        foreach (var token in sourceTokens)
        {
            var bestIndex = -1;
            var bestScore = 0d;
            for (var i = 0; i < targetTokens.Length; i++)
            {
                if (used[i])
                {
                    continue;
                }

                var score = TokenSimilarity(token, targetTokens[i]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }

            if (bestIndex >= 0 && bestScore >= 0.7)
            {
                used[bestIndex] = true;
                scoreSum += bestScore;
            }
        }

        return scoreSum / sourceTokens.Length;
    }

    private static double TokenSimilarity(
        string a,
        string b)
    {
        if (a == b)
        {
            return 1;
        }

        var minLength = Math.Min(a.Length, b.Length);
        if (minLength < 5)
        {
            return 0;
        }

        var distance = LevenshteinDistance(a, b);
        if (distance == 1)
        {
            return 0.92;
        }

        if (minLength >= 7 && distance == 2)
        {
            return 0.84;
        }

        return 0;
    }

    private static int LevenshteinDistance(
        string a,
        string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}

