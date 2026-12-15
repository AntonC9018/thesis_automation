using ScheduleLib.Dates;

namespace ScheduleLib.OnlineRegistry;

internal static class SharedLessonSession
{
    internal static LessonType NormalizeRegistryType(LessonType type)
    {
        if (type == LessonType.Prelegere)
        {
            return LessonType.Curs;
        }

        return type;
    }

    internal static bool IsMergeableSubGroup(SubGroup subGroup)
    {
        if (subGroup == SubGroup.All)
        {
            return true;
        }

        if (subGroup.IsLanguageSubGroup())
        {
            return true;
        }

        return false;
    }

    internal static bool MatchesPhysicalEvent(
        in LessonData first,
        in LessonData second,
        bool allowDifferentSpecialization)
    {
        if (first.Course != second.Course)
        {
            return false;
        }

        if (NormalizeRegistryType(first.Type) != NormalizeRegistryType(second.Type))
        {
            return false;
        }

        if (first.Room != second.Room)
        {
            return false;
        }

        if (first.Alternative != second.Alternative)
        {
            return false;
        }

        if (!first.Teachers.AsSpan().SequenceEqual(second.Teachers.AsSpan()))
        {
            return false;
        }

        if (!allowDifferentSpecialization && first.Specialization != second.Specialization)
        {
            return false;
        }

        if (IsMergeableSubGroup(first.SubGroup) && IsMergeableSubGroup(second.SubGroup))
        {
            return true;
        }

        if (first.SubGroup == second.SubGroup)
        {
            return true;
        }

        return false;
    }

    internal static bool HasSameScheduleTime(AnyLessonAccessor first, AnyLessonAccessor second)
    {
        if (first.Weekly is { } firstWeekly)
        {
            if (second.Weekly is not { } secondWeekly)
            {
                return false;
            }

            if (firstWeekly.Date == secondWeekly.Date)
            {
                return true;
            }

            return false;
        }

        if (first.OneTime is not { } firstOneTime)
        {
            return false;
        }

        if (second.OneTime is not { } secondOneTime)
        {
            return false;
        }

        if (firstOneTime.Date == secondOneTime.Date)
        {
            return true;
        }

        return false;
    }

    internal static bool OverlapsTimeSlot(
        Schedule schedule,
        AnyLessonAccessor first,
        AnyLessonAccessor second,
        IWeeklyScheduledDateProvider? weeklyDateProvider = null)
    {
        if (first.Weekly is { } firstWeekly)
        {
            if (second.Weekly is { } secondWeekly)
            {
                if (OverlapsWeekly(schedule, first: in firstWeekly.Date, second: in secondWeekly.Date))
                {
                    return true;
                }

                return false;
            }

            if (second.OneTime is { } secondOneTime)
            {
                if (OverlapsWeeklyAndOneTime(
                        schedule,
                        in firstWeekly.Date,
                        in secondOneTime.Date,
                        weeklyDateProvider))
                {
                    return true;
                }

                return false;
            }

            return false;
        }

        if (first.OneTime is not { } firstOneTime)
        {
            return false;
        }

        if (second.OneTime is { } secondOneTimeOther)
        {
            if (firstOneTime.Date == secondOneTimeOther.Date)
            {
                return true;
            }

            return false;
        }

        if (second.Weekly is { } secondWeeklyOther)
        {
            if (OverlapsWeeklyAndOneTime(
                    schedule,
                    in secondWeeklyOther.Date,
                    in firstOneTime.Date,
                    weeklyDateProvider))
            {
                return true;
            }

            return false;
        }

        return false;
    }

    private static bool OverlapsWeekly(
        Schedule schedule,
        in WeeklyLessonDate first,
        in WeeklyLessonDate second)
    {
        if (!PeriodsOverlap(schedule, first: first.Period, second: second.Period))
        {
            return false;
        }

        if (first.DayOfWeek != second.DayOfWeek)
        {
            return false;
        }

        if (first.TimeSlot != second.TimeSlot)
        {
            return false;
        }

        if (ParityOverlaps(first: first.Parity, second: second.Parity))
        {
            return true;
        }

        return false;
    }

    private static bool OverlapsWeeklyAndOneTime(
        Schedule schedule,
        in WeeklyLessonDate weekly,
        in OneTimeLessonDate oneTime,
        IWeeklyScheduledDateProvider? weeklyDateProvider)
    {
        if (weekly.TimeSlot != oneTime.TimeSlot)
        {
            return false;
        }

        if (oneTime.Date.DayOfWeek != weekly.DayOfWeek)
        {
            return false;
        }

        if (weekly.Period.IsSpecified)
        {
            var period = schedule.Get(weekly.Period);
            if (oneTime.Date < period.Start || oneTime.Date >= period.GetProjectedEndExclusive())
            {
                return false;
            }
        }

        if (weeklyDateProvider is not null)
        {
            var query = new GetScheduledDatesParams
            {
                From = oneTime.Date,
                To = oneTime.Date.AddDays(1),
                Day = weekly.DayOfWeek,
                Parity = weekly.Parity,
            };
            bool occursOnDate = weeklyDateProvider.Dates(query)
                .Contains(oneTime.Date);
            if (!occursOnDate)
            {
                return false;
            }
        }

        return true;
    }

    private static bool PeriodsOverlap(Schedule schedule, PeriodId first, PeriodId second)
    {
        if (first == second)
        {
            return true;
        }

        if (first.IsUnspecified || second.IsUnspecified)
        {
            return true;
        }

        var firstPeriod = schedule.Get(first);
        var secondPeriod = schedule.Get(second);
        var firstEnd = firstPeriod.GetProjectedEndExclusive();
        var secondEnd = secondPeriod.GetProjectedEndExclusive();
        if (firstPeriod.Start < secondEnd && secondPeriod.Start < firstEnd)
        {
            return true;
        }

        return false;
    }

    private static bool ParityOverlaps(Parity first, Parity second)
    {
        if (first == Parity.EveryWeek || second == Parity.EveryWeek)
        {
            return true;
        }

        if (first == second)
        {
            return true;
        }

        return false;
    }
}

internal static class CombinedSpecializationAudience
{
    internal static bool IsSpecializationOnly(GroupPartitionKey partition)
    {
        if (partition.SubGroup != SubGroup.All)
        {
            return false;
        }

        if (partition.Specialization == Specialization.All)
        {
            return false;
        }

        if (partition.Alternative == Alternative.All)
        {
            return true;
        }

        return false;
    }

    internal static bool MatchesLesson(
        Schedule schedule,
        CourseId course,
        GroupPartitionKey targetPartition,
        AnyLessonId lessonId,
        GroupPartitionKey lessonPartition,
        IWeeklyScheduledDateProvider? weeklyDateProvider = null)
    {
        var lessonRef = schedule.Get(lessonId);
        if (lessonRef.Lesson.Course != course)
        {
            return false;
        }

        if (lessonPartition == targetPartition)
        {
            return true;
        }

        if (!IsSpecializationOnly(targetPartition))
        {
            return false;
        }

        if (lessonPartition != GroupPartitionKey.All)
        {
            return false;
        }

        if (lessonRef.Lesson.Groups.IsEmpty)
        {
            return false;
        }

        foreach (var parent in lessonRef.Lesson.Groups)
        {
            if (HasSpecializationSplitForCourse(schedule, course, parent))
            {
                return false;
            }

            if (HasCoScheduledAlternativeCourse(
                    schedule,
                    lessonId,
                    lessonRef,
                    course,
                    parent,
                    weeklyDateProvider))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasSpecializationSplitForCourse(
        Schedule schedule,
        CourseId course,
        GroupId parent)
    {
        foreach (var candidate in schedule.EnumerateAllLessons())
        {
            if (!schedule.IsLessonActive(candidate.Id))
            {
                continue;
            }

            if (candidate.Lesson.Course != course)
            {
                continue;
            }

            if (candidate.Lesson.Specialization == Specialization.All)
            {
                continue;
            }

            if (candidate.Lesson.Groups.Contains(parent))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasCoScheduledAlternativeCourse(
        Schedule schedule,
        AnyLessonId lessonId,
        AnyLessonAccessor lessonRef,
        CourseId course,
        GroupId parent,
        IWeeklyScheduledDateProvider? weeklyDateProvider)
    {
        foreach (var candidate in schedule.EnumerateAllLessons())
        {
            if (candidate.Id == lessonId)
            {
                continue;
            }

            if (!schedule.IsLessonActive(candidate.Id))
            {
                continue;
            }

            if (candidate.Lesson.Course == course)
            {
                continue;
            }

            if (!candidate.Lesson.Groups.Contains(parent))
            {
                continue;
            }

            if (SharedLessonSession.OverlapsTimeSlot(
                    schedule,
                    first: lessonRef,
                    second: candidate,
                    weeklyDateProvider))
            {
                return true;
            }
        }

        return false;
    }
}
