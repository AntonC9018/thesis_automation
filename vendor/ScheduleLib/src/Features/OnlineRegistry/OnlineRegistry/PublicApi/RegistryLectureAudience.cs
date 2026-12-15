namespace ScheduleLib.OnlineRegistry;

internal static class RegistryLectureAudience
{
    internal static string Format(
        Schedule schedule,
        AnyLessonId id,
        LessonGroups? destinationGroups = null,
        Func<AnyLessonId, bool>? isCoOccurring = null)
    {
        return FormatMembers(
            schedule,
            memberIds: [id],
            destinationGroups: destinationGroups,
            isCoOccurring: isCoOccurring);
    }

    internal static string FormatMembers(
        Schedule schedule,
        IReadOnlyList<AnyLessonId> memberIds,
        LessonGroups? destinationGroups = null,
        Func<AnyLessonId, bool>? isCoOccurring = null)
    {
        var scopes = new List<string>(memberIds.Count);
        foreach (var id in memberIds)
        {
            CollectAudienceScopes(
                schedule,
                id,
                destinationGroups,
                isCoOccurring,
                scopes);
        }

        return string.Join(
            ", ",
            scopes.Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal));
    }

    private static void CollectAudienceScopes(
        Schedule schedule,
        AnyLessonId id,
        LessonGroups? destinationGroups,
        Func<AnyLessonId, bool>? isCoOccurring,
        List<string> scopes)
    {
        var source = schedule.Get(id);
        scopes.Add(RegistryTopicScope.Format(
            schedule,
            source.Lesson.Groups,
            source.Lesson.GroupPartitionKey));
        if (!SharedLessonSession.IsMergeableSubGroup(source.Lesson.SubGroup))
        {
            return;
        }

        foreach (var candidate in schedule.EnumerateAllLessons())
        {
            bool IsSameLessonForAnotherAudience()
            {
                if (!schedule.IsLessonActive(candidate.Id))
                {
                    return false;
                }
                if (candidate.Id == id)
                {
                    return false;
                }
                if (!SharedLessonSession.IsMergeableSubGroup(candidate.Lesson.SubGroup))
                {
                    return false;
                }

                bool AllowsDifferentSpecialization()
                {
                    if (destinationGroups is not { } allowed)
                    {
                        return false;
                    }

                    if (candidate.Lesson.Groups.IsEmpty)
                    {
                        return false;
                    }

                    if (candidate.Lesson.Groups.IsSubSetOf(allowed))
                    {
                        return true;
                    }

                    return false;
                }

                if (SharedLessonSession.MatchesPhysicalEvent(
                        first: source.Lesson,
                        second: candidate.Lesson,
                        allowDifferentSpecialization: AllowsDifferentSpecialization()))
                {
                    return true;
                }

                return false;
            }

            if (!IsSameLessonForAnotherAudience())
            {
                continue;
            }

            var sameTime = isCoOccurring is not null
                ? isCoOccurring(candidate.Id)
                : SharedLessonSession.HasSameScheduleTime(first: source, second: candidate);
            if (!sameTime || candidate.Lesson.Groups.IsSetEquals(source.Lesson.Groups))
            {
                continue;
            }

            string scope = RegistryTopicScope.Format(
                schedule,
                candidate.Lesson.Groups,
                candidate.Lesson.GroupPartitionKey);
            scopes.Add(scope);
        }
    }
}
