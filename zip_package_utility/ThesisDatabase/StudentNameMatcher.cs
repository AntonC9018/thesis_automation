using System.Collections.Immutable;
using ScheduleLib.Parsing;

namespace ThesisReview;

public enum NameMatchScope
{
    Latin,
    Cyrillic,
}

public enum UnmatchedReason
{
    None,
    InvalidInput,
    LowScore,
    NoCandidatesForScore,
    NoMatches,
}

public readonly record struct StudentMatchError(
    double BestScore,
    double SecondBestScore,
    UnmatchedReason Reason);

public readonly record struct StudentMatchResult(
    LocalStudentId StudentId,
    double BestScore,
    double SecondBestScore,
    UnmatchedReason Reason)
{
    public bool IsError => Reason != UnmatchedReason.None;
    public StudentMatchError GetError()
    {
        if (!IsError)
        {
            throw new InvalidOperationException("It's not an error, can't extract error!");
        }
        return new(
            BestScore,
            SecondBestScore,
            Reason);
    }

    public static StudentMatchResult Match(
        LocalStudentId studentId,
        double score)
    {
        return new(
            StudentId: studentId,
            BestScore: score,
            SecondBestScore: 0,
            Reason: UnmatchedReason.None);
    }

    public static StudentMatchResult NoMatch(UnmatchedReason reason)
    {
        return new(
            StudentId: LocalStudentId.Null,
            BestScore: 0,
            SecondBestScore: 0,
            Reason: reason);
    }

    public static StudentMatchResult LowScore(
        double score)
    {
        return new(
            StudentId: LocalStudentId.Null,
            BestScore: score,
            SecondBestScore: 0,
            Reason: UnmatchedReason.LowScore);
    }

    public static StudentMatchResult Ambiguous(
        double bestScore,
        double secondBestScore)
    {
        return new(
            StudentId: LocalStudentId.Null,
            BestScore: bestScore,
            SecondBestScore: secondBestScore,
            Reason: UnmatchedReason.LowScore);
    }
}

public readonly record struct WorkbookStudentNameBad(LocalStudentId Id)
{
}

// TODO:
// Should probably happen on import, 
// even though that would mean a matcher needs to exist in the student collection
public readonly record struct WorkbookStudentDuplicated(
    LocalStudentId OriginalId,
    LocalStudentId DuplicateId)
{
}

public sealed class StudentNameMatcher(
    ImmutableArray<StudentNameAlias> _aliases)
{
    public const double MinimumClearScore = 82;
    public const double MinimumScoreGap = 8;

    public static StudentNameMatcher Create(
        TaskExecutionContext context)
    {
        var builder = ImmutableArray.CreateBuilder<StudentNameAlias>();
        var students = context.Uni.Students;
        foreach (var studentId in students.Ids)
        {
            var student = students[studentId];

            var normalized = NameNormalizer.Normalize(student.Name);
            if (!normalized.IsValid)
            {
                context.Errors.Add(new WorkbookStudentNameBad(studentId));
                continue;
            }

            LocalStudentId? ExistingWithMatchingName()
            {
                foreach (var a in builder)
                {
                    if (a.Normalized.Equals(normalized))
                    {
                        return a.StudentId;
                    }
                }
                return null;
            }

            if (ExistingWithMatchingName() is { } existingId)
            {
                context.Errors.Add(new WorkbookStudentDuplicated(
                    existingId,
                    studentId));
                continue;
            }

            builder.Add(new(
                StudentId: studentId,
                DisplayName: student.Name,
                Normalized: normalized));
        }
    }

    public StudentMatchResult Match(
        Name name,
        NameMatchScope scope)
    {
        var query = NameNormalizer.Normalize(name);
        if (!query.IsValid)
        {
            return StudentMatchResult.NoMatch(UnmatchedReason.InvalidInput);
        }

        // TODO: Only keep track of 2 top candidates.
        var candidateScores = new Dictionary<LocalStudentId, (double Score, Name Alias)>();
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
            return StudentMatchResult.NoMatch(UnmatchedReason.NoCandidatesForScore);
        }

        if (candidateScores.Count == 0)
        {
            return StudentMatchResult.NoMatch(UnmatchedReason.NoMatches);
        }

        var ordered = candidateScores
            .OrderByDescending(x => x.Value.Score)
            .ToArray();
        var best = ordered[0];
        var bestScore = ordered[0].Value.Score;
        var secondScore = ordered.Length > 1 ? ordered[1].Value.Score : 0;
        if (bestScore < MinimumClearScore)
        {
            return StudentMatchResult.LowScore(bestScore);
        }

        if (secondScore > 0 && bestScore - secondScore < MinimumScoreGap)
        {
            return StudentMatchResult.Ambiguous(
                bestScore,
                secondScore);
        }

        return StudentMatchResult.Match(
            studentId: best.Key,
            score: bestScore);
    }

    private static bool IsAliasInScope(
        StudentNameAlias alias,
        NameMatchScope scope)
    {
        return scope switch
        {
            NameMatchScope.PackageLatin =>
                alias.Normalized.Script == NameScript.Latin,
            NameMatchScope.PackageCyrillic =>
                alias.Normalized.Script == NameScript.Cyrillic,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
        };
    }
}

public readonly record struct StudentNameAlias(
    LocalStudentId StudentId,
    Name DisplayName,
    NormalizedName Normalized);
