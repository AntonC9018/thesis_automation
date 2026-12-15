namespace ScheduleLib.OnlineRegistry;

/// <summary>Chooses lab destinations before reconciling any list for a course.</summary>
internal static class RegistryLessonRouting
{
    internal static RegistryLessonSelection Candidates(BuiltRegistryConfig config, LessonMatchParams parameters)
    {
        var merged = RegistryLabMerges.Select(config.LabMerges, parameters);
        if (merged.IsLabMerge)
        {
            return merged;
        }

        var filter = parameters.Filter;
        var lessons = MatchLessonHelper.MatchLessonCandidates(parameters)
            .Where(id =>
            {
                var lesson = parameters.Schedule.Get(id).Lesson;
                if (!IsCurrentLab(
                        config,
                        parameters.Schedule,
                        lesson))
                {
                    return false;
                }

                if (lesson.Type != LessonType.Lab)
                {
                    return true;
                }

                var lessonPartition = ProjectPartition(
                    config,
                    parameters.Schedule,
                    lesson);
                if (ContainsPartition(destination: filter.GroupPartition, source: lessonPartition))
                {
                    return true;
                }

                if (filter.Groups.IsCombined)
                {
                    if (CombinedSpecializationAudience.MatchesLesson(
                            parameters.Schedule,
                            filter.CourseId,
                            targetPartition: filter.GroupPartition,
                            id,
                            lessonPartition: lessonPartition,
                            weeklyDateProvider: parameters.WeeklyDateProvider))
                    {
                        return true;
                    }
                }

                return false;
            })
            .ToHashSet();
        foreach (var id in parameters.Lookup.LessonsOf(filter.CourseId))
        {
            if (!parameters.Schedule.IsLessonActive(id))
            {
                continue;
            }

            var lesson = parameters.Schedule.Get(id).Lesson;
            if (lesson.Type != LessonType.Lab)
            {
                continue;
            }

            if (!IsCurrentLab(
                    config,
                    parameters.Schedule,
                    lesson))
            {
                continue;
            }

            if (lesson.Groups.IsEmpty || !lesson.Groups.Any(filter.Groups.Value.Contains))
            {
                continue;
            }

            if (filter.Groups.IsCombined && !lesson.Groups.IsSubSetOf(filter.Groups.Value))
            {
                continue;
            }

            bool HasUnrelatedWildcardAudience()
            {
                if (!filter.Groups.IsWildcard)
                {
                    return false;
                }

                if (lesson.Groups.IsSubSetOf(filter.Groups.Value))
                {
                    return false;
                }

                if (!filter.Groups.Value.IsSubSetOf(lesson.Groups))
                {
                    return true;
                }

                return false;
            }

            if (HasUnrelatedWildcardAudience())
            {
                continue;
            }
            // A parent list can contain sessions of its subgroups; the topic identifies the audience.
            var partition = ProjectPartition(
                config,
                parameters.Schedule,
                lesson);
            if (ContainsPartition(destination: filter.GroupPartition, source: partition))
            {
                lessons.Add(id);
            }
            else if (filter.Groups.IsCombined)
            {
                if (CombinedSpecializationAudience.MatchesLesson(
                        parameters.Schedule,
                        filter.CourseId,
                        targetPartition: filter.GroupPartition,
                        id,
                        lessonPartition: partition,
                        weeklyDateProvider: parameters.WeeklyDateProvider))
                {
                    lessons.Add(id);
                }
            }
        }
        return new(lessons.ToList(), filter.GroupPartition);
    }

    internal static GroupPartitionKey ProjectPartition(
        BuiltRegistryConfig config,
        Schedule schedule,
        LessonData lesson)
    {
        if (ManualMerge(
                config,
                schedule,
                lesson) is not null)
        {
            return lesson.GroupPartitionKey with
            {
                SubGroup = SubGroup.All,
            };
        }

        return lesson.GroupPartitionKey;
    }

    internal static bool IsCurrentLab(
        BuiltRegistryConfig config,
        Schedule schedule,
        LessonData lesson)
    {
        return ManualMerge(
                config,
                schedule,
                lesson) is not { } merge
            || lesson.SubGroup == new SubGroup(merge.SourceSubGroup);
    }

    private static RegistryLabMergeRule? ManualMerge(
        BuiltRegistryConfig config,
        Schedule schedule,
        LessonData lesson)
    {
        if (lesson.Type != LessonType.Lab)
        {
            return null;
        }
        if (!lesson.Groups.IsSingleGroup)
        {
            return null;
        }

        var result = RegistryLabMerges.Find(
            config.LabMerges,
            schedule,
            lesson.Course,
            lesson.Groups,
            lesson.GroupPartitionKey with
            {
                SubGroup = SubGroup.All,
            });
        if (result is not null)
        {
            return result;
        }

        return null;
    }

    private static bool ContainsPartition(GroupPartitionKey destination, GroupPartitionKey source)
    {
        bool MatchesSubGroup()
        {
            if (destination.SubGroup == SubGroup.All)
            {
                return true;
            }

            if (destination.SubGroup == source.SubGroup)
            {
                return true;
            }

            return false;
        }

        bool MatchesSpecialization()
        {
            if (destination.Specialization == Specialization.All)
            {
                return true;
            }

            if (destination.Specialization == source.Specialization)
            {
                return true;
            }

            return false;
        }

        bool MatchesAlternative()
        {
            if (destination.Alternative == Alternative.All)
            {
                return true;
            }

            if (destination.Alternative == source.Alternative)
            {
                return true;
            }

            return false;
        }

        bool MatchesPartition()
        {
            if (!MatchesSubGroup())
            {
                return false;
            }
            if (!MatchesSpecialization())
            {
                return false;
            }

            if (MatchesAlternative())
            {
                return true;
            }

            return false;
        }

        if (MatchesPartition())
        {
            return true;
        }
        // Historical elective schedules use an Optional marker instead of the registry's named elective.
        if (destination.SubGroup != SubGroup.All)
        {
            return false;
        }
        if (destination.Specialization == Specialization.All)
        {
            return false;
        }
        if (destination.Alternative != Alternative.All)
        {
            return false;
        }

        if (source == new GroupPartitionKey(SpecialSubGroups.Optional, Specialization.All))
        {
            return true;
        }

        return false;
    }

    internal static Dictionary<Uri, Dictionary<AnyLessonId, LessonGroups>> Prioritize(
        Schedule schedule,
        IReadOnlyList<RegistryLessonDestination> destinations,
        RegistrySyncDiagnostics? diagnostics)
    {
        return Prioritize(
            schedule,
            destinations,
            diagnostics,
            out _);
    }

    internal static Dictionary<Uri, Dictionary<AnyLessonId, LessonGroups>> Prioritize(
        Schedule schedule,
        IReadOnlyList<RegistryLessonDestination> destinations,
        RegistrySyncDiagnostics? diagnostics,
        out bool hasUnresolvedAudience)
    {
        hasUnresolvedAudience = false;
        var result = destinations.ToDictionary(keySelector: destination => destination.Group.Uri,
            elementSelector: _ => new Dictionary<AnyLessonId, LessonGroups>());
        foreach (var id in destinations.SelectMany(destination => destination.Selection.Lessons)
                     .Distinct())
        {
            var lessonAccessor = schedule.Get(id);
            var lesson = lessonAccessor.Lesson;
            bool isSharedLecture = IsSharedLecture(lesson.Type);
            foreach (var parent in lesson.Groups)
            {
                var eligible = destinations.Where(destination => destination.Selection.Lessons.Contains(id)
                        && destination.Group.Groups.Value.Contains(parent))
                    .ToArray();
                if (eligible.Length == 0)
                {
                    continue;
                }

                // Ordinary and additional-courses (SE) rosters share the same schedule
                // audience and attendance source, so precedence competes only within each
                // variant. Lectures (Curs/Prelegere) prefer shared multi-parent lists;
                // Labs and Seminars prefer individual group lists. Equal-precedence ties
                // within one variant remain ambiguous and skip writing.
                foreach (var variant in eligible.GroupBy(destination => destination.Group.IsAdditionalCourses))
                {
                    var candidates = variant.ToArray();
                    var winners = SelectWinners(
                        schedule,
                        lessonAccessor,
                        isSharedLecture,
                        candidates);
                    if (winners.Length > 1)
                    {
                        hasUnresolvedAudience = true;

                        if (diagnostics is not null)
                        {
                            var courseName = schedule.Get(lesson.Course).FullName;
                            var groupName = schedule.Get(parent).Name;
                            diagnostics.ReportAmbiguousRegistryDestination(
                                course: courseName,
                                @group: groupName);
                        }

                        continue;
                    }
                    foreach (var destination in winners)
                    {
                        AddAudience(
                            result,
                            destination,
                            id,
                            parent);
                    }
                }
            }
        }
        return result;

        static void AddAudience(
            Dictionary<Uri, Dictionary<AnyLessonId, LessonGroups>> result,
            RegistryLessonDestination destination,
            AnyLessonId id,
            GroupId parent)
        {
            if (!result[destination.Group.Uri].TryGetValue(id, out var audience))
            {
                audience = new LessonGroups();
            }

            audience.Add(parent);
            result[destination.Group.Uri][id] = audience;
        }
    }

    private static bool IsSharedLecture(LessonType lessonType)
    {
        if (lessonType is LessonType.Curs or LessonType.Prelegere)
        {
            return true;
        }

        return false;
    }

    private readonly record struct LecturePrecedenceRank(
        int Tier,
        int CoveredSessionParents,
        int SecondarySpecificity) : IComparable<LecturePrecedenceRank>
    {
        public int CompareTo(LecturePrecedenceRank other)
        {
            int tierCompare = Tier.CompareTo(other.Tier);
            if (tierCompare != 0)
            {
                return tierCompare;
            }

            int coveredCompare = CoveredSessionParents.CompareTo(other.CoveredSessionParents);
            if (coveredCompare != 0)
            {
                return coveredCompare;
            }

            return SecondarySpecificity.CompareTo(other.SecondarySpecificity);
        }
    }

    private readonly record struct RankedDestination(
        RegistryLessonDestination Destination,
        LecturePrecedenceRank Rank);

    private static RegistryLessonDestination[] SelectWinners(
        Schedule schedule,
        AnyLessonAccessor lessonAccessor,
        bool isSharedLecture,
        RegistryLessonDestination[] candidates)
    {
        if (!isSharedLecture)
        {
            var bestSpecificity = candidates.Max(destination => Specificity(destination.Group));
            return candidates
                .Where(destination => Specificity(destination.Group) == bestSpecificity)
                .ToArray();
        }

        var ranked = new RankedDestination[candidates.Length];
        LecturePrecedenceRank bestRank = default;
        for (int index = 0; index < candidates.Length; index++)
        {
            var destination = candidates[index];
            var rank = LectureRank(schedule, lessonAccessor, destination);
            ranked[index] = new RankedDestination(Destination: destination, Rank: rank);
            if (index == 0 || rank.CompareTo(bestRank) > 0)
            {
                bestRank = rank;
            }
        }

        var winners = new List<RegistryLessonDestination>();
        foreach (var entry in ranked)
        {
            if (entry.Rank.CompareTo(bestRank) == 0)
            {
                winners.Add(entry.Destination);
            }
        }

        return winners.ToArray();
    }

    private static LecturePrecedenceRank LectureRank(
        Schedule schedule,
        AnyLessonAccessor lessonAccessor,
        RegistryLessonDestination destination)
    {
        var group = destination.Group;
        bool isResolvedShared = group.Groups.Value.Count > 1;
        if (!isResolvedShared)
        {
            return new LecturePrecedenceRank(
                Tier: 0,
                CoveredSessionParents: 1,
                SecondarySpecificity: Specificity(group));
        }

        var coveredParents = new HashSet<GroupId>();
        var sourceLesson = lessonAccessor.Lesson;
        foreach (var candidateId in destination.Selection.Lessons)
        {
            var candidateAccessor = schedule.Get(candidateId);

            bool IsSamePhysicalSession()
            {
                if (candidateId == lessonAccessor.Id)
                {
                    return true;
                }

                if (!SharedLessonSession.MatchesPhysicalEvent(
                        first: sourceLesson,
                        second: candidateAccessor.Lesson,
                        allowDifferentSpecialization: true))
                {
                    return false;
                }

                if (SharedLessonSession.HasSameScheduleTime(first: lessonAccessor, second: candidateAccessor))
                {
                    return true;
                }

                return false;
            }

            if (!IsSamePhysicalSession())
            {
                continue;
            }

            foreach (var parent in candidateAccessor.Lesson.Groups)
            {
                if (group.Groups.Value.Contains(parent))
                {
                    coveredParents.Add(parent);
                }
            }
        }

        if (coveredParents.Count <= 1)
        {
            return new LecturePrecedenceRank(
                Tier: 0,
                CoveredSessionParents: coveredParents.Count,
                SecondarySpecificity: Specificity(group));
        }

        return new LecturePrecedenceRank(
            Tier: 1,
            CoveredSessionParents: coveredParents.Count,
            SecondarySpecificity: PartitionSpecificity(group.GroupPartition));
    }

    private static int PartitionSpecificity(GroupPartitionKey partition)
    {
        int specificity = 0;
        if (partition.SubGroup != SubGroup.All)
        {
            specificity += 100;
        }
        if (partition.Specialization != Specialization.All)
        {
            specificity += 10;
        }
        if (partition.Alternative != Alternative.All)
        {
            specificity += 10;
        }
        return specificity;
    }

    private static int Specificity(GroupLink group)
    {
        var explicitParent = (!group.Groups.IsWildcard && !group.Groups.IsCombined && group.Groups.Value.IsSingleGroup);
        var specificity = explicitParent ? 1000 : 0;
        specificity += PartitionSpecificity(group.GroupPartition);
        return specificity - group.Groups.Value.Count;
    }
}
