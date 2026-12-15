using System.Collections.Immutable;
using ScheduleLib.Builders;
using ScheduleLib.Dates;

namespace ScheduleLib.OnlineRegistry;

internal readonly record struct EffectiveOccurrence(
    int InstanceId,
    AnyLessonId LessonId,
    DateTime DateTime,
    DateTime? OriginalDateTime,
    bool IsExtra);

internal readonly record struct LogicalLessonKey(
    CourseId Course,
    LessonGroups Groups,
    GroupPartitionKey Partition,
    LessonType NormalizedType);

internal readonly record struct OccurrenceIdentity(
    AnyLessonId LessonId,
    DateTime DateTime);

internal readonly record struct FilteredOutLesson(
    AnyLessonId LessonId,
    LogicalLessonKey LogicalKey);

internal readonly record struct ExtraTemplateKey(
    LogicalLessonKey LogicalKey,
    DayOfWeek? DayOfWeek,
    TimeSlot TimeSlot,
    Parity? Parity,
    DateOnly? OneTimeDate);

internal sealed class EffectiveLessonTimeline
{
    private readonly Schedule _schedule;
    private readonly BuiltRegistryConfig _config;
    private readonly ImmutableArray<EffectiveOccurrence> _occurrences;
    private readonly ImmutableArray<LessonWithDate> _removedOrOriginalOccurrences;
    private readonly HashSet<OccurrenceIdentity> _activeOccurrenceKeys;
    private readonly HashSet<AnyLessonId> _lessonsWithOccurrences;
    private readonly HashSet<AnyLessonId> _missingDateRangeLessons;
    private readonly Dictionary<AnyLessonId, LogicalLessonKey> _logicalKeys;

    private EffectiveLessonTimeline(
        Schedule schedule,
        BuiltRegistryConfig config,
        ImmutableArray<EffectiveOccurrence> occurrences,
        ImmutableArray<LessonWithDate> removedOrOriginalOccurrences,
        HashSet<AnyLessonId> missingDateRangeLessons,
        Dictionary<AnyLessonId, LogicalLessonKey> logicalKeys)
    {
        _schedule = schedule;
        _config = config;
        _occurrences = occurrences;
        _removedOrOriginalOccurrences = removedOrOriginalOccurrences;
        _activeOccurrenceKeys = occurrences
            .Select(occ => new OccurrenceIdentity(occ.LessonId, occ.DateTime))
            .ToHashSet();
        _lessonsWithOccurrences = occurrences
            .Select(occ => occ.LessonId)
            .ToHashSet();
        _missingDateRangeLessons = missingDateRangeLessons;
        _logicalKeys = logicalKeys;
    }

    internal ImmutableArray<EffectiveOccurrence> AllOccurrences => _occurrences;

    internal bool HasOccurrenceAt(AnyLessonId lessonId, DateTime dateTime)
    {
        return _activeOccurrenceKeys.Contains(new OccurrenceIdentity(lessonId, dateTime));
    }

    internal static EffectiveLessonTimeline Build(
        Schedule schedule,
        ScheduledDateTimeProvider dateTimeProvider,
        Semester semester,
        ILessonFilter lessonFilter,
        BuiltRegistryConfig config,
        IReadOnlyList<LessonChangeRule> changes,
        CancellationToken cancellationToken = default)
    {
        var activeLessons = new List<AnyLessonId>();
        var filteredOutLessons = new List<FilteredOutLesson>();
        var logicalKeys = new Dictionary<AnyLessonId, LogicalLessonKey>();
        var missingDateRangeLessons = new HashSet<AnyLessonId>();
        var occurrences = new List<EffectiveOccurrence>();
        int nextInstanceId = 1;

        foreach (var lesson in schedule.EnumerateAllLessons())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!schedule.IsLessonActive(lesson.Id))
            {
                continue;
            }

            if (!RegistryLessonRouting.IsCurrentLab(config, schedule, lesson.Lesson))
            {
                continue;
            }

            var projectedPartition = RegistryLessonRouting.ProjectPartition(config, schedule, lesson.Lesson);
            var normalizedType = SharedLessonSession.NormalizeRegistryType(lesson.Lesson.Type);
            var logicalKey = new LogicalLessonKey(
                Course: lesson.Lesson.Course,
                Groups: lesson.Lesson.Groups.Ordered(),
                Partition: projectedPartition,
                NormalizedType: normalizedType);

            var ids = new List<AnyLessonId> { lesson.Id };
            var filter = new LessonSearchFilter(
                lesson.Lesson.Course,
                new FoundGroups
                {
                    Value = lesson.Lesson.Groups,
                    IsWildcard = lesson.Lesson.Groups.Count > 1,
                },
                lesson.Lesson.GroupPartitionKey);
            var validity = lessonFilter.Filter(new(
                filter,
                schedule,
                ids));
            if (validity.Decision is LessonValidityDecision.Skip or LessonValidityDecision.Error || ids.Count == 0)
            {
                filteredOutLessons.Add(new FilteredOutLesson(lesson.Id, logicalKey));
                continue;
            }

            logicalKeys[lesson.Id] = logicalKey;

            try
            {
                var datedLessons = dateTimeProvider.GetSorted(new()
                {
                    Lessons = ids,
                    Semester = semester,
                });
                activeLessons.Add(lesson.Id);
                foreach (var dated in datedLessons)
                {
                    int instanceId = nextInstanceId;
                    nextInstanceId += 1;
                    occurrences.Add(new EffectiveOccurrence(
                        InstanceId: instanceId,
                        LessonId: dated.LessonId,
                        DateTime: dated.DateTime,
                        OriginalDateTime: dated.DateTime,
                        IsExtra: false));
                }
            }
            catch (MissingSemesterDateRangeException)
            {
                missingDateRangeLessons.Add(lesson.Id);
            }
        }

        var removedOrOriginal = new List<LessonWithDate>();
        if (changes.Count > 0)
        {
            var applier = new ChangeApplier(
                schedule,
                dateTimeProvider,
                semester,
                config,
                activeLessons,
                filteredOutLessons,
                logicalKeys,
                occurrences,
                removedOrOriginal,
                nextInstanceId);
            applier.ApplyAll(changes);
        }

        occurrences.Sort((left, right) =>
        {
            int dateCompare = left.DateTime.CompareTo(right.DateTime);
            if (dateCompare != 0)
            {
                return dateCompare;
            }

            int regularityCompare = left.LessonId.Regularity.CompareTo(right.LessonId.Regularity);
            if (regularityCompare != 0)
            {
                return regularityCompare;
            }

            return left.LessonId.Id.CompareTo(right.LessonId.Id);
        });

        return new EffectiveLessonTimeline(
            schedule,
            config,
            occurrences.ToImmutableArray(),
            removedOrOriginal.ToImmutableArray(),
            missingDateRangeLessons,
            logicalKeys);
    }

    /// <summary>
    /// Reports whether any of the lessons keeps an effective occurrence,
    /// without materializing the occurrences.
    /// </summary>
    /// <exception cref="MissingSemesterDateRangeException">
    /// A lesson has no date range for the semester.
    /// </exception>
    internal bool HasAnyOccurrence(IEnumerable<AnyLessonId> lessons)
    {
        var lessonSet = ValidateAndCollectLessons(lessons);
        return lessonSet.Overlaps(_lessonsWithOccurrences);
    }

    internal LessonWithDate[] GetSorted(IEnumerable<AnyLessonId> lessons)
    {
        var lessonSet = ValidateAndCollectLessons(lessons);
        if (lessonSet.Count == 0)
        {
            return [];
        }

        var result = new List<LessonWithDate>();
        foreach (var occurrence in _occurrences)
        {
            if (!lessonSet.Contains(occurrence.LessonId))
            {
                continue;
            }

            result.Add(new LessonWithDate
            {
                LessonId = occurrence.LessonId,
                DateTime = occurrence.DateTime,
            });
        }

        return result.ToArray();
    }

    internal LessonWithDate[] GetOriginalAndEffective(IEnumerable<AnyLessonId> lessons)
    {
        var lessonSet = ValidateAndCollectLessons(lessons);
        if (lessonSet.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<OccurrenceIdentity>();
        var result = new List<LessonWithDate>();

        void AddUnique(AnyLessonId lessonId, DateTime dateTime)
        {
            if (!seen.Add(new OccurrenceIdentity(lessonId, dateTime)))
            {
                return;
            }

            result.Add(new LessonWithDate
            {
                LessonId = lessonId,
                DateTime = dateTime,
            });
        }

        foreach (var occurrence in _occurrences)
        {
            if (!lessonSet.Contains(occurrence.LessonId))
            {
                continue;
            }

            AddUnique(occurrence.LessonId, occurrence.DateTime);
            if (occurrence.OriginalDateTime is { } originalDateTime && originalDateTime != occurrence.DateTime)
            {
                AddUnique(occurrence.LessonId, originalDateTime);
            }
        }

        foreach (var removed in _removedOrOriginalOccurrences)
        {
            if (!lessonSet.Contains(removed.LessonId))
            {
                continue;
            }

            AddUnique(removed.LessonId, removed.DateTime);
        }

        result.Sort((left, right) => left.DateTime.CompareTo(right.DateTime));
        return result.ToArray();
    }

    private HashSet<AnyLessonId> ValidateAndCollectLessons(IEnumerable<AnyLessonId> lessons)
    {
        var lessonSet = new HashSet<AnyLessonId>();
        foreach (var id in lessons)
        {
            if (_missingDateRangeLessons.Contains(id))
            {
                var lesson = _schedule.Get(id).Lesson;
                var groupName = lesson.Groups.ToString(_schedule);
                throw MissingSemesterDateRangeException.ForMissingRange(groupName);
            }

            lessonSet.Add(id);
        }

        return lessonSet;
    }

    internal GroupPartitionKey ProjectedPartition(AnyLessonId lessonId)
    {
        if (_logicalKeys.TryGetValue(lessonId, out var key))
        {
            return key.Partition;
        }

        var lesson = _schedule.Get(lessonId).Lesson;
        return RegistryLessonRouting.ProjectPartition(_config, _schedule, lesson);
    }

    private sealed class ChangeApplier(
        Schedule schedule,
        ScheduledDateTimeProvider dateTimeProvider,
        Semester semester,
        BuiltRegistryConfig config,
        List<AnyLessonId> activeLessons,
        List<FilteredOutLesson> filteredOutLessons,
        Dictionary<AnyLessonId, LogicalLessonKey> logicalKeys,
        List<EffectiveOccurrence> occurrences,
        List<LessonWithDate> removedOrOriginal,
        int nextInstanceId)
    {
        private readonly HashSet<int> _modifiedInstanceIds = [];
        private readonly List<EffectiveOccurrence> _modifiedHistory = [];
        private int _nextInstanceId = nextInstanceId;

        public void ApplyAll(IReadOnlyList<LessonChangeRule> changes)
        {
            LessonChangesConfig.ValidateRules(changes);

            for (int ruleIndex = 0; ruleIndex < changes.Count; ruleIndex++)
            {
                var rule = changes[ruleIndex];
                switch (rule.Kind)
                {
                    case LessonChangeKind.Skip:
                        {
                            ApplySkip(ruleIndex, rule);
                            break;
                        }
                    case LessonChangeKind.Reschedule:
                        {
                            ApplyReschedule(ruleIndex, rule, rule.To!);
                            break;
                        }
                    case LessonChangeKind.Extra:
                        {
                            ApplyExtra(ruleIndex, rule, rule.To!);
                            break;
                        }
                    default:
                        {
                            throw new UnsupportedLessonChangeKindException(ruleIndex, rule.Kind, rule.Id);
                        }
                }
            }

            foreach (var modified in _modifiedHistory)
            {
                removedOrOriginal.Add(new LessonWithDate
                {
                    LessonId = modified.LessonId,
                    DateTime = modified.OriginalDateTime ?? modified.DateTime,
                });
                if (modified.OriginalDateTime is { } orig && orig != modified.DateTime)
                {
                    removedOrOriginal.Add(new LessonWithDate
                    {
                        LessonId = modified.LessonId,
                        DateTime = modified.DateTime,
                    });
                }
            }
        }

        private void ApplySkip(int ruleIndex, LessonChangeRule rule)
        {
            EnsureNoConflictWithModifiedHistory(ruleIndex, rule);
            var matchedIndices = FindMatchingOccurrences(occurrences, rule.Match);
            ValidateMatchCount(
                ruleIndex: ruleIndex,
                rule: rule,
                count: matchedIndices.Count);

            foreach (int index in matchedIndices)
            {
                var occ = occurrences[index];
                EnsureNotAlreadyModified(ruleIndex, rule.Id, occ);
                var logicalKey = logicalKeys[occ.LessonId];
                var date = DateOnly.FromDateTime(occ.DateTime);
                EnsureNoAssessmentConflict(
                    logicalKey,
                    ruleIndex,
                    rule.Id,
                    date,
                    LessonChangeAssessmentConflictReason.SkipAssessmentDate);
            }

            for (int i = matchedIndices.Count - 1; i >= 0; i--)
            {
                var occ = occurrences[matchedIndices[i]];
                _modifiedInstanceIds.Add(occ.InstanceId);
                _modifiedHistory.Add(occ);
                occurrences.RemoveAt(matchedIndices[i]);
            }
        }

        private void ApplyReschedule(
            int ruleIndex,
            LessonChangeRule rule,
            LessonChangeTarget target)
        {
            EnsureNoConflictWithModifiedHistory(ruleIndex, rule);
            var matchedIndices = FindMatchingOccurrences(occurrences, rule.Match);
            ValidateMatchCount(
                ruleIndex: ruleIndex,
                rule: rule,
                count: matchedIndices.Count);

            var matchedIndexSet = matchedIndices.ToHashSet();
            var replacements = new List<EffectiveOccurrence>(matchedIndices.Count);

            foreach (int index in matchedIndices)
            {
                var occ = occurrences[index];
                EnsureNotAlreadyModified(ruleIndex, rule.Id, occ);
                var logicalKey = logicalKeys[occ.LessonId];
                var originalDate = DateOnly.FromDateTime(occ.DateTime);
                EnsureNoAssessmentConflict(
                    logicalKey,
                    ruleIndex,
                    rule.Id,
                    originalDate,
                    LessonChangeAssessmentConflictReason.RescheduleAwayFromAssessmentDate);

                ValidateTargetDateInSemesterAndNotHoliday(occ.LessonId, ruleIndex, rule.Id, target.Date);

                var newTime = target.Time ?? TimeOnly.FromDateTime(occ.DateTime);
                var newDateTime = new DateTime(target.Date, newTime);

                EnsureNoSlotCollision(
                    matchedIndexSet,
                    replacements,
                    logicalKey,
                    occ.LessonId,
                    ruleIndex,
                    rule.Id,
                    newDateTime);

                if (HasSameDateOtherOccurrence(
                        matchedIndexSet,
                        replacements,
                        logicalKey,
                        target.Date))
                {
                    EnsureNoAssessmentConflict(
                        logicalKey,
                        ruleIndex,
                        rule.Id,
                        target.Date,
                        LessonChangeAssessmentConflictReason.DuplicateLessonOnAssessmentDate);
                }

                replacements.Add(new EffectiveOccurrence(
                    InstanceId: occ.InstanceId,
                    LessonId: occ.LessonId,
                    DateTime: newDateTime,
                    OriginalDateTime: occ.OriginalDateTime ?? occ.DateTime,
                    IsExtra: occ.IsExtra));
            }

            for (int i = matchedIndices.Count - 1; i >= 0; i--)
            {
                var occ = occurrences[matchedIndices[i]];
                _modifiedInstanceIds.Add(occ.InstanceId);
                _modifiedHistory.Add(occ);
                occurrences.RemoveAt(matchedIndices[i]);
            }

            occurrences.AddRange(replacements);
        }

        private void ApplyExtra(
            int ruleIndex,
            LessonChangeRule rule,
            LessonChangeTarget target)
        {
            var candidates = new List<AnyLessonId>();
            foreach (var lessonId in activeLessons)
            {
                var logicalKey = logicalKeys[lessonId];
                if (!MatchesLessonMetadata(logicalKey, rule.Match))
                {
                    continue;
                }

                if (rule.Match.Time is { } matchTime)
                {
                    var slotStart = dateTimeProvider.GetTimeSlotInterval(lessonId).Start;
                    if (slotStart != matchTime)
                    {
                        continue;
                    }
                }

                if (rule.Match.Date is { } matchDate)
                {
                    bool HasMatchDate()
                    {
                        foreach (var occ in occurrences)
                        {
                            if (occ.LessonId != lessonId)
                            {
                                continue;
                            }

                            if (DateOnly.FromDateTime(occ.DateTime) == matchDate)
                            {
                                return true;
                            }
                        }

                        return false;
                    }

                    if (!HasMatchDate())
                    {
                        continue;
                    }
                }

                candidates.Add(lessonId);
            }

            var templates = SelectExtraTemplates(candidates, target.Date);
            ValidateMatchCount(
                ruleIndex: ruleIndex,
                rule: rule,
                count: templates.Count);

            var additions = new List<EffectiveOccurrence>(templates.Count);
            var emptyExcluded = new HashSet<int>();
            foreach (var templateId in templates)
            {
                var logicalKey = logicalKeys[templateId];
                ValidateTargetDateInSemesterAndNotHoliday(templateId, ruleIndex, rule.Id, target.Date);

                if (HasSameDateOtherOccurrence(
                        emptyExcluded,
                        additions,
                        logicalKey,
                        target.Date))
                {
                    EnsureNoAssessmentConflict(
                        logicalKey,
                        ruleIndex,
                        rule.Id,
                        target.Date,
                        LessonChangeAssessmentConflictReason.DuplicateLessonOnAssessmentDate);
                }

                var targetTime = target.Time ?? dateTimeProvider.GetTimeSlotInterval(templateId).Start;
                var newDateTime = new DateTime(target.Date, targetTime);

                EnsureNoSlotCollision(
                    emptyExcluded,
                    additions,
                    logicalKey,
                    templateId,
                    ruleIndex,
                    rule.Id,
                    newDateTime);

                int instanceId = _nextInstanceId;
                _nextInstanceId += 1;
                additions.Add(new EffectiveOccurrence(
                    InstanceId: instanceId,
                    LessonId: templateId,
                    DateTime: newDateTime,
                    OriginalDateTime: null,
                    IsExtra: true));
            }

            occurrences.AddRange(additions);
        }

        /// <summary>
        /// Collapses templates of one logical lesson split across schedule periods.
        /// Within each slot, the period of the preferred template wins,
        /// and every template from that period is kept:
        /// distinct same-period lessons are not collapsed.
        /// The result does not depend on the order in which candidates are visited.
        /// </summary>
        private List<AnyLessonId> SelectExtraTemplates(
            List<AnyLessonId> candidates,
            DateOnly targetDate)
        {
            var preferredBySlot = new Dictionary<ExtraTemplateKey, AnyLessonId>();
            var slotKeys = new List<ExtraTemplateKey>(candidates.Count);
            foreach (var lessonId in candidates)
            {
                var slotKey = CreateExtraTemplateKey(logicalKeys[lessonId], lessonId);
                slotKeys.Add(slotKey);
                if (!preferredBySlot.TryGetValue(slotKey, out var preferred))
                {
                    preferredBySlot[slotKey] = lessonId;
                    continue;
                }

                if (IsPreferredTemplate(candidate: lessonId, current: preferred, targetDate: targetDate))
                {
                    preferredBySlot[slotKey] = lessonId;
                }
            }

            var templates = new List<AnyLessonId>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                var lessonId = candidates[i];
                var preferred = preferredBySlot[slotKeys[i]];
                if (HasDistinctPeriod(candidate: lessonId, current: preferred))
                {
                    continue;
                }

                templates.Add(lessonId);
            }

            return templates;
        }

        private ExtraTemplateKey CreateExtraTemplateKey(LogicalLessonKey logicalKey, AnyLessonId lessonId)
        {
            var accessor = schedule.Get(lessonId);
            if (accessor.Weekly is { } weekly)
            {
                return new ExtraTemplateKey(
                    LogicalKey: logicalKey,
                    DayOfWeek: weekly.Date.DayOfWeek,
                    TimeSlot: weekly.Date.TimeSlot,
                    Parity: weekly.Date.Parity,
                    OneTimeDate: null);
            }

            if (accessor.OneTime is { } oneTime)
            {
                return new ExtraTemplateKey(
                    LogicalKey: logicalKey,
                    DayOfWeek: null,
                    TimeSlot: oneTime.Date.TimeSlot,
                    Parity: null,
                    OneTimeDate: oneTime.Date.Date);
            }

            return new ExtraTemplateKey(
                LogicalKey: logicalKey,
                DayOfWeek: null,
                TimeSlot: default,
                Parity: null,
                OneTimeDate: null);
        }

        private bool HasDistinctPeriod(AnyLessonId candidate, AnyLessonId current)
        {
            var candidateAccessor = schedule.Get(candidate);
            var currentAccessor = schedule.Get(current);
            if (candidateAccessor.Weekly is { } candidateWeekly && currentAccessor.Weekly is { } currentWeekly)
            {
                if (candidateWeekly.Date.Period != currentWeekly.Date.Period)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsPreferredTemplate(AnyLessonId candidate, AnyLessonId current, DateOnly targetDate)
        {
            bool candidateContains = PeriodContainsDate(candidate, targetDate);
            bool currentContains = PeriodContainsDate(current, targetDate);
            if (candidateContains != currentContains)
            {
                return candidateContains;
            }

            var candidatePeriod = PeriodOrder(candidate);
            var currentPeriod = PeriodOrder(current);
            if (candidatePeriod != currentPeriod)
            {
                if (candidatePeriod > currentPeriod)
                {
                    return true;
                }

                return false;
            }

            if (candidate.Id > current.Id)
            {
                return true;
            }

            return false;
        }

        private bool PeriodContainsDate(AnyLessonId lessonId, DateOnly targetDate)
        {
            var accessor = schedule.Get(lessonId);
            if (accessor.Weekly is not { } weekly)
            {
                return false;
            }

            var periodId = weekly.Date.Period;
            if (!periodId.IsSpecified)
            {
                return true;
            }

            var period = schedule.Get(periodId);
            if (targetDate < period.Start)
            {
                return false;
            }

            if (period.End is { } periodEnd && targetDate >= periodEnd)
            {
                return false;
            }

            return true;
        }

        private int PeriodOrder(AnyLessonId lessonId)
        {
            var accessor = schedule.Get(lessonId);
            if (accessor.Weekly is { } weekly)
            {
                if (weekly.Date.Period.IsSpecified)
                {
                    return weekly.Date.Period.Value;
                }

                return -1;
            }

            return int.MaxValue;
        }

        private void EnsureNoConflictWithModifiedHistory(int ruleIndex, LessonChangeRule rule)
        {
            if (_modifiedHistory.Count == 0)
            {
                return;
            }

            var conflicts = FindMatchingOccurrences(_modifiedHistory, rule.Match);
            if (conflicts.Count == 0)
            {
                return;
            }

            var conflict = _modifiedHistory[conflicts[0]];
            throw new ConflictingLessonChangeException(
                ruleIndex,
                conflict.LessonId,
                conflict.OriginalDateTime ?? conflict.DateTime,
                rule.Id);
        }

        private List<int> FindMatchingOccurrences(
            List<EffectiveOccurrence> source,
            LessonChangeSelector selector)
        {
            var indices = new List<int>();
            for (int index = 0; index < source.Count; index++)
            {
                var occ = source[index];
                var logicalKey = logicalKeys[occ.LessonId];
                if (!MatchesLessonMetadata(logicalKey, selector))
                {
                    continue;
                }

                if (selector.Date is { } matchDate)
                {
                    if (DateOnly.FromDateTime(occ.DateTime) != matchDate)
                    {
                        continue;
                    }
                }

                if (selector.Time is { } matchTime)
                {
                    if (TimeOnly.FromDateTime(occ.DateTime) != matchTime)
                    {
                        continue;
                    }
                }

                indices.Add(index);
            }

            return indices;
        }

        private bool MatchesLessonMetadata(LogicalLessonKey logicalKey, LessonChangeSelector selector)
        {
            if (!string.IsNullOrWhiteSpace(selector.Course))
            {
                var course = schedule.Get(logicalKey.Course);
                var expectedCourse = selector.Course.Trim();
                bool matchesCourse = false;
                foreach (var name in course.Names)
                {
                    if (string.Equals(a: name, b: expectedCourse, StringComparison.OrdinalIgnoreCase))
                    {
                        matchesCourse = true;
                        break;
                    }
                }

                if (!matchesCourse)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(selector.Group))
            {
                var expectedGroup = selector.Group.Trim();
                bool matchesGroup = false;
                foreach (var groupId in logicalKey.Groups)
                {
                    var groupName = schedule.Get(groupId).Name;
                    if (string.Equals(a: groupName, b: expectedGroup, StringComparison.OrdinalIgnoreCase))
                    {
                        matchesGroup = true;
                        break;
                    }
                }

                if (!matchesGroup)
                {
                    return false;
                }
            }

            if (selector.LessonType is { } expectedType)
            {
                var normalizedExpected = SharedLessonSession.NormalizeRegistryType(expectedType);
                if (logicalKey.NormalizedType != normalizedExpected)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(selector.SubGroup))
            {
                var expectedSubGroup = new SubGroup(selector.SubGroup.Trim());
                if (logicalKey.Partition.SubGroup != expectedSubGroup)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(selector.Specialization))
            {
                var expectedSpec = new Specialization(selector.Specialization.Trim());
                if (logicalKey.Partition.Specialization != expectedSpec)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(selector.Alternative))
            {
                var expectedAlt = new Alternative(selector.Alternative.Trim());
                if (logicalKey.Partition.Alternative != expectedAlt)
                {
                    return false;
                }
            }

            return true;
        }

        private void ValidateMatchCount(
            int ruleIndex,
            LessonChangeRule rule,
            int count)
        {
            if (count == 0)
            {
                bool excludedByFilter = MatchesAnyFilteredOutLesson(rule.Match);
                throw new LessonChangeSelectorNoMatchException(
                    ruleIndex,
                    rule.Kind,
                    rule.Id,
                    excludedByFilter);
            }

            if (count > 1 && !rule.MatchMultiple)
            {
                throw new LessonChangeSelectorAmbiguousException(
                    ruleIndex: ruleIndex,
                    rule.Kind,
                    matchCount: count,
                    rule.Id);
            }
        }

        /// <summary>
        /// Reports whether the lesson filter excluded a lesson the selector would have matched,
        /// including its date and time. When the excluded lesson's occurrences cannot be dated,
        /// a dated selector is not reported as excluded, since that cannot be established.
        /// </summary>
        private bool MatchesAnyFilteredOutLesson(LessonChangeSelector selector)
        {
            foreach (var filteredOut in filteredOutLessons)
            {
                if (!MatchesLessonMetadata(filteredOut.LogicalKey, selector))
                {
                    continue;
                }

                if (selector.Date is null && selector.Time is null)
                {
                    return true;
                }

                if (HasOccurrenceMatchingSelectorDateTime(filteredOut.LessonId, selector))
                {
                    return true;
                }
            }

            return false;
        }

        private bool HasOccurrenceMatchingSelectorDateTime(
            AnyLessonId lessonId,
            LessonChangeSelector selector)
        {
            List<LessonWithDate> datedLessons;
            try
            {
                var sortedLessons = dateTimeProvider.GetSorted(new()
                {
                    Lessons = [lessonId],
                    Semester = semester,
                });
                datedLessons = sortedLessons.ToList();
            }
            catch (MissingSemesterDateRangeException)
            {
                return false;
            }

            foreach (var dated in datedLessons)
            {
                if (selector.Date is { } matchDate && DateOnly.FromDateTime(dated.DateTime) != matchDate)
                {
                    continue;
                }

                if (selector.Time is { } matchTime && TimeOnly.FromDateTime(dated.DateTime) != matchTime)
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private void EnsureNotAlreadyModified(int ruleIndex, string? ruleId, EffectiveOccurrence occurrence)
        {
            if (_modifiedInstanceIds.Contains(occurrence.InstanceId))
            {
                throw new ConflictingLessonChangeException(
                    ruleIndex,
                    occurrence.LessonId,
                    occurrence.OriginalDateTime ?? occurrence.DateTime,
                    ruleId);
            }
        }

        private void ValidateTargetDateInSemesterAndNotHoliday(
            AnyLessonId lessonId,
            int ruleIndex,
            string? ruleId,
            DateOnly targetDate)
        {
            var semesterRange = dateTimeProvider.GetSemesterInterval(lessonId, semester);
            if (targetDate < semesterRange.Start || targetDate > semesterRange.EndInclusive)
            {
                throw new LessonChangeTargetOutOfSemesterException(
                    ruleIndex,
                    targetDate: targetDate,
                    semesterStart: semesterRange.Start,
                    semesterEndInclusive: semesterRange.EndInclusive,
                    ruleId: ruleId);
            }

            if (dateTimeProvider.IsHoliday(targetDate))
            {
                throw new LessonChangeTargetOnHolidayException(ruleIndex, targetDate, ruleId);
            }
        }

        private void EnsureNoAssessmentConflict(
            LogicalLessonKey logicalKey,
            int ruleIndex,
            string? ruleId,
            DateOnly date,
            LessonChangeAssessmentConflictReason reason)
        {
            if (config.Assessments.Count == 0)
            {
                return;
            }

            foreach (var parent in logicalKey.Groups)
            {
                var singleParent = new LessonGroups { parent };
                var rules = RegistryAssessments.Find(
                    config.Assessments,
                    schedule,
                    logicalKey.Course,
                    in singleParent,
                    logicalKey.Partition);
                foreach (var assessment in rules)
                {
                    var normalizedAssessmentType = SharedLessonSession.NormalizeRegistryType(assessment.LessonType);
                    if (normalizedAssessmentType != logicalKey.NormalizedType)
                    {
                        continue;
                    }

                    if (assessment.Dates.Contains(date))
                    {
                        throw new LessonChangeAssessmentConflictException(
                            ruleIndex,
                            date,
                            logicalKey.NormalizedType,
                            reason,
                            ruleId);
                    }
                }
            }
        }

        private void EnsureNoSlotCollision(
            HashSet<int> excludedIndices,
            List<EffectiveOccurrence> pendingAdditions,
            LogicalLessonKey logicalKey,
            AnyLessonId lessonId,
            int ruleIndex,
            string? ruleId,
            DateTime targetDateTime)
        {
            if (AnyActiveOccurrenceMatches(
                    excludedIndices,
                    pendingAdditions,
                    logicalKey,
                    occ => occ.DateTime == targetDateTime))
            {
                throw new LessonChangeTargetSlotCollisionException(
                    ruleIndex,
                    lessonId,
                    targetDateTime,
                    ruleId);
            }
        }

        private bool HasSameDateOtherOccurrence(
            HashSet<int> excludedIndices,
            List<EffectiveOccurrence> pendingAdditions,
            LogicalLessonKey logicalKey,
            DateOnly targetDate)
        {
            return AnyActiveOccurrenceMatches(
                excludedIndices,
                pendingAdditions,
                logicalKey,
                occ => DateOnly.FromDateTime(occ.DateTime) == targetDate);
        }

        private bool AnyActiveOccurrenceMatches(
            HashSet<int> excludedIndices,
            List<EffectiveOccurrence> pendingAdditions,
            LogicalLessonKey logicalKey,
            Func<EffectiveOccurrence, bool> predicate)
        {
            for (int index = 0; index < occurrences.Count; index++)
            {
                if (excludedIndices.Contains(index))
                {
                    continue;
                }

                var existing = occurrences[index];
                if (logicalKeys[existing.LessonId] != logicalKey)
                {
                    continue;
                }

                if (predicate(existing))
                {
                    return true;
                }
            }

            foreach (var pending in pendingAdditions)
            {
                if (logicalKeys[pending.LessonId] != logicalKey)
                {
                    continue;
                }

                if (predicate(pending))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
