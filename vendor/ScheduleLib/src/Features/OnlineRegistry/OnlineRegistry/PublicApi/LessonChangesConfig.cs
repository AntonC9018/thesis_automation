using System.Globalization;
using Anton.LayeredData;
using Anton.LayeredData.Retrieval;
using Microsoft.Extensions.DependencyInjection;

namespace ScheduleLib.OnlineRegistry;

public enum LessonChangeKind
{
    Skip,
    Reschedule,
    Extra,
}

public sealed class LessonChangeSelector
{
    public string? Course { get; set; }
    public string? Group { get; set; }
    public LessonType? LessonType { get; set; }
    public string? SubGroup { get; set; }
    public string? Specialization { get; set; }
    public string? Alternative { get; set; }
    public DateOnly? Date { get; set; }
    public TimeOnly? Time { get; set; }

    public bool IsEmpty
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Course))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(Group))
            {
                return false;
            }
            if (LessonType is not null)
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(SubGroup))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(Specialization))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(Alternative))
            {
                return false;
            }
            if (Date is not null)
            {
                return false;
            }
            if (Time is not null)
            {
                return false;
            }
            return true;
        }
    }
}

public sealed class LessonChangeTarget
{
    public required DateOnly Date { get; set; }
    public TimeOnly? Time { get; set; }
}

public sealed class LessonChangeRule
{
    public string? Id { get; set; }
    public required LessonChangeKind Kind { get; set; }
    public required LessonChangeSelector Match { get; set; }
    public LessonChangeTarget? To { get; set; }
    public bool MatchMultiple { get; set; }
}

internal readonly record struct LessonChangeRuleKey(
    string? ExplicitId,
    LessonChangeKind Kind,
    string? Course,
    string? Group,
    LessonType? LessonType,
    string? SubGroup,
    string? Specialization,
    string? Alternative,
    DateOnly? MatchDate,
    TimeOnly? MatchTime,
    DateOnly? ToDate,
    TimeOnly? ToTime,
    bool MatchMultiple)
{
    public static LessonChangeRuleKey FromRule(LessonChangeRule rule)
    {
        if (!string.IsNullOrWhiteSpace(rule.Id))
        {
            return new LessonChangeRuleKey(
                ExplicitId: rule.Id.Trim(),
                Kind: default,
                Course: null,
                Group: null,
                LessonType: null,
                SubGroup: null,
                Specialization: null,
                Alternative: null,
                MatchDate: null,
                MatchTime: null,
                ToDate: null,
                ToTime: null,
                MatchMultiple: false);
        }

        return new LessonChangeRuleKey(
            ExplicitId: null,
            Kind: rule.Kind,
            Course: rule.Match?.Course,
            Group: rule.Match?.Group,
            LessonType: rule.Match?.LessonType,
            SubGroup: rule.Match?.SubGroup,
            Specialization: rule.Match?.Specialization,
            Alternative: rule.Match?.Alternative,
            MatchDate: rule.Match?.Date,
            MatchTime: rule.Match?.Time,
            ToDate: rule.To?.Date,
            ToTime: rule.To?.Time,
            MatchMultiple: rule.MatchMultiple);
    }
}

public enum LessonChangeAssessmentConflictReason
{
    SkipAssessmentDate,
    RescheduleAwayFromAssessmentDate,
    DuplicateLessonOnAssessmentDate,
}

/// <summary>Per-teacher manual schedule adjustments (skip, reschedule, extra).</summary>
public sealed class LessonChangesConfig : INodeData<LessonChangesConfig>
{
    public static NodeDataKey<LessonChangesConfig> Key { get; } =
        NodeDataKey.Registry.Register<LessonChangesConfig>();

    public List<LessonChangeRule> Changes { get; set; } = [];

    public void Validate()
    {
        ValidateRules(Changes);
    }

    public static void ValidateRules(IReadOnlyList<LessonChangeRule> changes)
    {
        for (int ruleIndex = 0; ruleIndex < changes.Count; ruleIndex++)
        {
            var rule = changes[ruleIndex];
            if (rule.Match is null || rule.Match.IsEmpty)
            {
                throw new EmptyLessonChangeSelectorException(ruleIndex, rule.Kind, rule.Id);
            }

            switch (rule.Kind)
            {
                case LessonChangeKind.Skip:
                    {
                        if (rule.To is not null)
                        {
                            throw new UnexpectedLessonChangeTargetException(ruleIndex, rule.Id);
                        }

                        break;
                    }
                case LessonChangeKind.Reschedule:
                case LessonChangeKind.Extra:
                    {
                        if (rule.To is null)
                        {
                            throw new MissingLessonChangeTargetException(ruleIndex, rule.Kind, rule.Id);
                        }

                        if (rule.MatchMultiple && rule.To.Time is { } targetTime)
                        {
                            throw new InvalidBulkLessonChangeTimeException(
                                ruleIndex,
                                rule.Kind,
                                targetTime,
                                rule.Id);
                        }

                        break;
                    }
                default:
                    {
                        throw new UnsupportedLessonChangeKindException(ruleIndex, rule.Kind, rule.Id);
                    }
            }
        }
    }

    public static void Register(IServiceCollection services)
    {
        services.RegisterBasicOperationsAndMergers<LessonChangesConfig>();
        services.AddKeyEqualityComparer((LessonChangeRule rule) => LessonChangeRuleKey.FromRule(rule));
        services.AddConfigProvider(Key);
    }
}

public abstract class LessonChangeConfigurationException(
    int ruleIndex,
    string? ruleId,
    string message)
    : Exception(message)
{
    public int RuleIndex { get; } = ruleIndex;
    public string? RuleId { get; } = NormalizeRuleId(ruleId);

    internal static string FormatRuleLabel(int ruleIndex, string? ruleId)
    {
        var normalized = NormalizeRuleId(ruleId);
        if (normalized is not null)
        {
            return $"#{ruleIndex + 1} (id '{normalized}')";
        }

        return $"#{ruleIndex + 1}";
    }

    private static string? NormalizeRuleId(string? ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId))
        {
            return null;
        }

        return ruleId.Trim();
    }
}

public sealed class EmptyLessonChangeSelectorException(
    int ruleIndex,
    LessonChangeKind kind,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} ({kind}) has an empty match selector; specify at least one filter field.")
{
    public LessonChangeKind Kind { get; } = kind;
}

public sealed class MissingLessonChangeTargetException(
    int ruleIndex,
    LessonChangeKind kind,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} ({kind}) requires a target 'to' date.")
{
    public LessonChangeKind Kind { get; } = kind;
}

public sealed class UnexpectedLessonChangeTargetException(
    int ruleIndex,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} (Skip) must not specify a 'to' target.")
{
}

public sealed class InvalidBulkLessonChangeTimeException(
    int ruleIndex,
    LessonChangeKind kind,
    TimeOnly targetTime,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} ({kind}) cannot set 'to.time' ({targetTime.ToString("HH:mm", CultureInfo.InvariantCulture)}) with 'matchMultiple: true'. Reschedule or add each lesson individually to change times.")
{
    public LessonChangeKind Kind { get; } = kind;
    public TimeOnly TargetTime { get; } = targetTime;
}

public sealed class LessonChangeSelectorNoMatchException(
    int ruleIndex,
    LessonChangeKind kind,
    string? ruleId = null,
    bool excludedByLessonFilter = false)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: FormatMessage(ruleIndex, kind, ruleId, excludedByLessonFilter))
{
    public LessonChangeKind Kind { get; } = kind;
    public bool ExcludedByLessonFilter { get; } = excludedByLessonFilter;

    private static string FormatMessage(
        int ruleIndex,
        LessonChangeKind kind,
        string? ruleId,
        bool excludedByLessonFilter)
    {
        var label = FormatRuleLabel(ruleIndex, ruleId);
        if (excludedByLessonFilter)
        {
            return $"Lesson change rule {label} ({kind}) matched 0 active lessons; matching lessons exist in the schedule but were excluded by the active lesson filter (for example skipAttendance).";
        }

        return $"Lesson change rule {label} ({kind}) matched 0 lessons in the selected teacher's schedule.";
    }
}

public sealed class LessonChangeSelectorAmbiguousException(
    int ruleIndex,
    LessonChangeKind kind,
    int matchCount,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} ({kind}) matched {matchCount} lessons; refine the selector or set 'matchMultiple: true'.")
{
    public LessonChangeKind Kind { get; } = kind;
    public int MatchCount { get; } = matchCount;
}

public sealed class ConflictingLessonChangeException(
    int ruleIndex,
    AnyLessonId lessonId,
    DateTime originalDateTime,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} conflicts with an earlier change on lesson {lessonId.Id} at {originalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.")
{
    public AnyLessonId LessonId { get; } = lessonId;
    public DateTime OriginalDateTime { get; } = originalDateTime;
}

public sealed class LessonChangeTargetSlotCollisionException(
    int ruleIndex,
    AnyLessonId lessonId,
    DateTime targetDateTime,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} target {targetDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} collides with an existing active occurrence of lesson {lessonId.Id}.")
{
    public AnyLessonId LessonId { get; } = lessonId;
    public DateTime TargetDateTime { get; } = targetDateTime;
}

public sealed class LessonChangeTargetOutOfSemesterException(
    int ruleIndex,
    DateOnly targetDate,
    DateOnly semesterStart,
    DateOnly semesterEndInclusive,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} target date {targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} is outside the semester range [{semesterStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, {semesterEndInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}].")
{
    public DateOnly TargetDate { get; } = targetDate;
    public DateOnly SemesterStart { get; } = semesterStart;
    public DateOnly SemesterEndInclusive { get; } = semesterEndInclusive;
}

public sealed class LessonChangeTargetOnHolidayException(
    int ruleIndex,
    DateOnly targetDate,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} target date {targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} falls on a configured holiday.")
{
    public DateOnly TargetDate { get; } = targetDate;
}

public sealed class LessonChangeAssessmentConflictException(
    int ruleIndex,
    DateOnly date,
    LessonType lessonType,
    LessonChangeAssessmentConflictReason reason,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} conflicts with a configured {lessonType} assessment on {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}: {FormatReason(reason)}")
{
    public DateOnly Date { get; } = date;
    public LessonType LessonType { get; } = lessonType;
    public LessonChangeAssessmentConflictReason Reason { get; } = reason;

    private static string FormatReason(LessonChangeAssessmentConflictReason reason)
    {
        return reason switch
        {
            LessonChangeAssessmentConflictReason.SkipAssessmentDate =>
                "cannot skip a configured assessment date.",
            LessonChangeAssessmentConflictReason.RescheduleAwayFromAssessmentDate =>
                "cannot reschedule away from a configured assessment date.",
            LessonChangeAssessmentConflictReason.DuplicateLessonOnAssessmentDate =>
                "cannot create a duplicate same-type lesson on a configured assessment date.",
            _ => "assessment date conflict.",
        };
    }
}

public sealed class UnsupportedLessonChangeKindException(
    int ruleIndex,
    LessonChangeKind kind,
    string? ruleId = null)
    : LessonChangeConfigurationException(
        ruleIndex,
        ruleId: ruleId,
        message: $"Lesson change rule {FormatRuleLabel(ruleIndex, ruleId)} has unsupported kind '{kind}'.")
{
    public LessonChangeKind Kind { get; } = kind;
}
