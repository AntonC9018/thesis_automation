using System.Diagnostics;
using ScheduleLib.Dates;

namespace ScheduleLib.OnlineRegistry;

public readonly record struct LessonSearchFilter
{
    public readonly CourseId CourseId;
    public readonly FoundGroups Groups;
    public GroupPartitionKey GroupPartition { get; init; }

    public LessonSearchFilter(
        CourseId courseId,
        FoundGroups groups,
        GroupPartitionKey groupPartition)
    {
        CourseId = courseId;
        Groups = groups;
        GroupPartition = groupPartition;
    }
}

internal readonly record struct LessonMatchParams
{
    public readonly LessonSearchFilter Filter;
    public readonly ScheduleLookup Lookup;
    public readonly Schedule Schedule;
    public readonly IWeeklyScheduledDateProvider? WeeklyDateProvider;

    public LessonMatchParams(
        LessonSearchFilter filter,
        ScheduleLookup lookup,
        Schedule schedule,
        IWeeklyScheduledDateProvider? weeklyDateProvider = null)
    {
        Filter = filter;
        Lookup = lookup;
        Schedule = schedule;
        WeeklyDateProvider = weeklyDateProvider;
    }
}

internal static class MatchLessonHelper
{
    internal static IEnumerable<AnyLessonId> MatchLessonsInSchedule(LessonMatchParams p)
    {
        return MatchLessonCandidates(p)
            .Where(id =>
            {
                var lesson = p.Schedule.Get(id).Lesson;
                return !IsUnsafeIntakeLab(p.Filter.Groups, lesson);
            });
    }

    internal static List<AnyLessonId> FindUnsafeIntakeLabs(LessonMatchParams p)
    {
        return MatchLessonCandidates(p)
            .Where(id =>
            {
                var lesson = p.Schedule.Get(id).Lesson;
                return IsUnsafeIntakeLab(p.Filter.Groups, lesson);
            })
            .ToList();
    }

    private static bool IsUnsafeIntakeLab(FoundGroups groups, LessonData lesson)
    {
        if (lesson.Type != LessonType.Lab)
        {
            return false;
        }

        if (groups.IsWildcard || !groups.Value.IsSingleGroup)
        {
            return true;
        }

        return false;
    }

    internal static IEnumerable<AnyLessonId> MatchLessonCandidates(LessonMatchParams p)
    {
        {
            bool yielded = false;
            foreach (var x in MatchLessonsImpl(p, p.Filter.GroupPartition))
            {
                yield return x;
                yielded = true;
            }

            if (yielded || p.Filter.Groups.IsCombined)
            {
                yield break;
            }
        }

        {
            var groupPartition = p.Filter.GroupPartition;
            if (groupPartition != GroupPartitionKey.All)
            {
                groupPartition = new(SpecialSubGroups.Optional, Specialization.All);
            }
            foreach (var x in MatchLessonsImpl(p, groupPartition))
            {
                yield return x;
            }
        }
    }

    internal static bool MatchesPartition(
        Schedule schedule,
        LessonData lesson,
        GroupPartitionKey partition)
    {
        if (lesson.GroupPartitionKey == partition)
        {
            return true;
        }

        bool RequiresPartitionedMatch()
        {
            if (partition != GroupPartitionKey.All)
            {
                return true;
            }

            if (lesson.Specialization != Specialization.All)
            {
                return true;
            }

            if (lesson.Alternative != Alternative.All)
            {
                return true;
            }

            if (lesson.Groups.IsEmpty)
            {
                return true;
            }

            return false;
        }

        if (RequiresPartitionedMatch())
        {
            return false;
        }
        // The ordinary registry destination represents the parent's teaching language;
        // another language subgroup has its own destination.
        if (!lesson.SubGroup.IsLanguageSubGroup())
        {
            return false;
        }

        bool MatchesParentLanguageSubGroup(GroupId group)
        {
            var groupLanguage = schedule.Get(group).Language;
            if (groupLanguage is not (Language.Ro or Language.Ru or Language.En))
            {
                return false;
            }

            var expectedSubGroup = SpecialSubGroups.FromLanguage(groupLanguage);
            if (expectedSubGroup == lesson.SubGroup)
            {
                return true;
            }

            return false;
        }

        if (lesson.Groups.All(MatchesParentLanguageSubGroup))
        {
            return true;
        }

        return false;
    }

    private static IEnumerable<AnyLessonId> MatchLessonsImpl(
        LessonMatchParams p,
        GroupPartitionKey groupPartition)
    {
        var lessonsOfCourse = p.Lookup.LessonsOf(p.Filter.CourseId);
        foreach (var lessonId in lessonsOfCourse)
        {
            if (!p.Schedule.IsLessonActive(lessonId))
            {
                continue;
            }

            var lesson = p.Schedule.Get(lessonId);
            if (p.Filter.Groups.IsCombined)
            {
                if (!CombinedSpecializationAudience.MatchesLesson(
                        p.Schedule,
                        p.Filter.CourseId,
                        targetPartition: groupPartition,
                        lessonId,
                        lessonPartition: lesson.Lesson.GroupPartitionKey,
                        weeklyDateProvider: p.WeeklyDateProvider))
                {
                    continue;
                }
            }
            else if (!MatchesPartition(
                         p.Schedule,
                         lesson.Lesson,
                         groupPartition))
            {
                continue;
            }

            ref readonly var g = ref p.Filter.Groups;

            if (g.IsCombined)
            {
                // Combined registry cohorts can have separate parent-group lessons.
                // A lesson must be entirely within the confirmed resolved parents.
                if (lesson.Lesson.Groups.IsEmpty || !lesson.Lesson.Groups.IsSubSetOf(g.Value))
                {
                    continue;
                }
            }
            else if (g.IsWildcard)
            {
                if (lesson.Lesson.Groups.IsEmpty
                    || !g.Value.IsSubSetOf(lesson.Lesson.Groups)
                    && !lesson.Lesson.Groups.IsSubSetOf(g.Value))
                {
                    continue;
                }
            }
            else
            {
                Debug.Assert(g.Value.IsSingleGroup);
                if (!lesson.Lesson.Groups.Contains(g.Value[0]))
                {
                    continue;
                }
            }

            yield return lessonId;
        }
    }
}
