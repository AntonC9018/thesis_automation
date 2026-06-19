using ScheduleLib;

namespace ThesisReview;

public enum NameMatchScope
{
    WorkbookLatin,
    PackageLatin,
    PackageCyrillic,
}

public readonly record struct StudentMatchResult(
    LocalStudentId StudentId,
    double Score,
    string Reason)
{
    public bool HasValue => StudentId.Value >= 0;

    public static StudentMatchResult Match(
        LocalStudentId studentId,
        double score)
    {
        return new(
            StudentId: studentId,
            Score: score,
            Reason: "");
    }

    public static StudentMatchResult NoMatch(string reason)
    {
        return new(
            StudentId: new(-1),
            Score: 0,
            Reason: reason);
    }
}

public sealed class StudentNameMatcher
{
    public const double MinimumClearScore = 82;
    public const double MinimumScoreGap = 8;

    private readonly IReadOnlyList<StudentNameAlias> _aliases;

    private StudentNameMatcher(IReadOnlyList<StudentNameAlias> aliases)
    {
        _aliases = aliases;
    }

    public static StudentNameMatcher CreateWorkbookMatcher(StudentPackageCollection students)
    {
        var aliases = new List<StudentNameAlias>();
        foreach (var studentId in students.Ids)
        {
            var student = students[studentId];
            AddAlias(
                aliases: aliases,
                studentId: studentId,
                displayName: student.StudentDisplayName,
                isWorkbookName: true);
        }

        return new(aliases);
    }

    public static StudentNameMatcher CreatePackageMatcher(StudentPackageCollection students)
    {
        var aliases = new List<StudentNameAlias>();
        foreach (var studentId in students.Ids)
        {
            var student = students[studentId];
            AddAlias(
                aliases: aliases,
                studentId: studentId,
                displayName: student.StudentDisplayName,
                isWorkbookName: true);
            foreach (var alias in student.LatinAliases)
            {
                AddAlias(
                    aliases: aliases,
                    studentId: studentId,
                    displayName: alias,
                    isWorkbookName: false);
            }
            foreach (var alias in student.CyrillicAliases)
            {
                AddAlias(
                    aliases: aliases,
                    studentId: studentId,
                    displayName: alias,
                    isWorkbookName: false);
            }
        }

        return new(aliases);
    }

    public StudentMatchResult Match(
        string rawName,
        NameMatchScope scope)
    {
        var query = NameNormalizer.Normalize(rawName);
        if (!query.IsValid)
        {
            return StudentMatchResult.NoMatch($"invalid OCR name '{rawName}'");
        }

        var candidateScores = new Dictionary<LocalStudentId, (double Score, string Alias)>();
        var candidateCount = 0;
        foreach (var alias in _aliases)
        {
            if (!IsAliasInScope(alias, scope))
            {
                continue;
            }
            candidateCount++;

            var score = NameNormalizer.Score(query, alias.Normalized);
            if (score <= 0)
            {
                continue;
            }

            if (!candidateScores.TryGetValue(alias.StudentId, out var previous)
                || score > previous.Score)
            {
                candidateScores[alias.StudentId] = (score, alias.DisplayName);
            }
        }

        if (candidateCount == 0)
        {
            return StudentMatchResult.NoMatch($"no candidate names for scope {scope}");
        }

        if (candidateScores.Count == 0)
        {
            return StudentMatchResult.NoMatch($"no name match for '{rawName}'");
        }

        var ordered = candidateScores
            .OrderByDescending(x => x.Value.Score)
            .ToArray();
        var best = ordered[0];
        var secondScore = ordered.Length > 1 ? ordered[1].Value.Score : 0;
        if (best.Value.Score < MinimumClearScore)
        {
            return StudentMatchResult.NoMatch(
                $"low confidence for '{rawName}' score={best.Value.Score:0.##}");
        }

        if (secondScore > 0 && best.Value.Score - secondScore < MinimumScoreGap)
        {
            return StudentMatchResult.NoMatch(
                $"ambiguous name '{rawName}' best={best.Value.Score:0.##}, second={secondScore:0.##}");
        }

        return StudentMatchResult.Match(
            studentId: best.Key,
            score: best.Value.Score);
    }

    private static bool IsAliasInScope(
        StudentNameAlias alias,
        NameMatchScope scope)
    {
        return scope switch
        {
            NameMatchScope.WorkbookLatin =>
                alias.IsWorkbookName && alias.Normalized.Script == NameScript.Latin,
            NameMatchScope.PackageLatin =>
                alias.Normalized.Script == NameScript.Latin,
            NameMatchScope.PackageCyrillic =>
                alias.Normalized.Script == NameScript.Cyrillic,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
        };
    }

    private static void AddAlias(
        List<StudentNameAlias> aliases,
        LocalStudentId studentId,
        string displayName,
        bool isWorkbookName)
    {
        var normalized = NameNormalizer.Normalize(displayName);
        if (!normalized.IsValid)
        {
            return;
        }

        if (aliases.Any(x =>
                x.StudentId == studentId
                && x.Normalized.Ordered == normalized.Ordered))
        {
            return;
        }

        aliases.Add(new(
            StudentId: studentId,
            DisplayName: displayName,
            Normalized: normalized,
            IsWorkbookName: isWorkbookName));
    }
}

public readonly record struct StudentNameAlias(
    LocalStudentId StudentId,
    string DisplayName,
    NormalizedName Normalized,
    bool IsWorkbookName);
