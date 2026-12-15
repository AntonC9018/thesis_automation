using System.Collections.Immutable;
using ScheduleLib.Builders;

namespace ScheduleLib.OnlineRegistry;

internal readonly record struct SessionInstanceKey(DateTime DateTime, AnyLessonId LessonId);

internal readonly record struct PreparedAudienceBucket(
    LessonInstance[] Local,
    RemoteLessonInstance[] Remote,
    RegistryAssessments.ReservedAssessments Reservation);

internal sealed class RegistrySessionPlanner
{
    private readonly record struct MemberAssessmentCandidate(
        RegistryAssessmentRule Rule,
        AudienceTopicBucketKey Member);

    /// <param name="EligibleSessionsByType">
    /// Bucket session indexes each rule may reserve: the sessions of its type
    /// that every audience member contributing the rule attends.
    /// </param>
    private readonly record struct BucketAssessmentRules(
        RegistryAssessmentRule[] Rules,
        Dictionary<LessonType, HashSet<int>> EligibleSessionsByType);

    private readonly record struct PhysicalSessionKey(
        DateTime DateTime,
        LessonType RegistryLessonType,
        CourseId Course,
        RoomId Room,
        Alternative Alternative,
        SubGroup MergeSubGroupKey,
        string TeachersKey);

    private readonly record struct MergedSessionMetadata(
        string Scope,
        ImmutableArray<AnyLessonId> MemberLessonIds);

    private readonly record struct AudienceTopicBucketKey(
        LessonGroups Groups,
        GroupPartitionKey Partition);

    private readonly record struct MemberTopicSequenceKey(
        LessonType SourceType,
        LessonGroups Groups,
        GroupPartitionKey Partition);

    private readonly record struct SessionMemberTopicKey(
        SessionInstanceKey Session,
        AnyLessonId MemberId);

    private readonly Schedule _schedule;
    private readonly BuiltRegistryConfig _config;
    private readonly EffectiveLessonTimeline _timeline;
    private readonly CourseId _courseId;
    private readonly GroupLink _group;
    private readonly Dictionary<AnyLessonId, LessonGroups> _audiences;
    private readonly RegistrySyncDiagnostics? _diagnostics;
    private readonly Dictionary<SessionInstanceKey, MergedSessionMetadata> _sessionMetadata = [];

    public RegistrySessionPlanner(
        Schedule schedule,
        BuiltRegistryConfig config,
        EffectiveLessonTimeline timeline,
        CourseId courseId,
        GroupLink group,
        Dictionary<AnyLessonId, LessonGroups> audiences,
        RegistrySyncDiagnostics? diagnostics,
        LessonInstance[] rawLocalInstances,
        string[] baseKnownScopes)
    {
        _schedule = schedule;
        _config = config;
        _timeline = timeline;
        _courseId = courseId;
        _group = group;
        _audiences = audiences;
        _diagnostics = diagnostics;

        var mergedInstances = new List<LessonInstance>();
        foreach (var session in rawLocalInstances.GroupBy(SessionKeyOf))
        {
            var orderedMembers = session
                .OrderBy(MemberScope, StringComparer.Ordinal)
                .ThenBy(member => member.LessonId.Regularity)
                .ThenBy(member => member.LessonId.Id)
                .ToArray();
            var representative = orderedMembers[0];
            var memberIds = orderedMembers
                .Select(member => member.LessonId)
                .Distinct()
                .ToImmutableArray();

            string mergedScope = FormatMergedScope(representative, orderedMembers, memberIds);
            _sessionMetadata[new SessionInstanceKey(representative.DateTime, representative.LessonId)] =
                new MergedSessionMetadata(
                    Scope: mergedScope,
                    MemberLessonIds: memberIds);

            mergedInstances.Add(representative with
            {
                Attendance = MergeSessionAttendance(orderedMembers),
            });
        }

        LocalInstances = mergedInstances
            .OrderBy(local => local.DateTime)
            .ThenBy(local => local.RegistryLessonType)
            .ThenBy(Scope, StringComparer.Ordinal)
            .ToArray();

        KnownScopes = baseKnownScopes
            .Concat(rawLocalInstances.Select(MemberScope))
            .Concat(CollectLegacyLectureScopes(rawLocalInstances))
            .Concat(LocalInstances.Select(Scope))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public LessonInstance[] LocalInstances { get; }
    public string[] KnownScopes { get; }

    public string Scope(LessonInstance local)
    {
        if (_sessionMetadata.TryGetValue(
                new SessionInstanceKey(local.DateTime, local.LessonId),
                out var metadata))
        {
            return metadata.Scope;
        }

        return MemberScope(local);
    }

    public ImmutableArray<AnyLessonId> SessionMembers(LessonInstance local)
    {
        if (_sessionMetadata.TryGetValue(
                new SessionInstanceKey(local.DateTime, local.LessonId),
                out var metadata))
        {
            return metadata.MemberLessonIds;
        }

        return [local.LessonId];
    }

    public LessonGroups TopicGroups(LessonInstance local) => _audiences[local.LessonId].Ordered();

    public string? ResolveScope(RemoteLessonInstance remote, string oldScope)
    {
        var matchingType = LocalInstances.Where(local => remote.LessonType == LessonType.Unspecified
                || local.RegistryLessonType == remote.LessonType)
            .ToArray();
        var direct = matchingType.Where(local =>
        {
            string a = Scope(local);
            string b = oldScope;
            return string.Equals(a: a, b: b, StringComparison.OrdinalIgnoreCase);
        });
        if (direct.Any())
        {
            return Scope(direct.First());
        }

        var migrated = matchingType.Where(local => MatchesLegacyMemberScope(local, oldScope))
            .ToArray();
        var atTime = migrated.Where(local => local.DateTime == remote.DateTime)
            .ToArray();
        var matchingLessons = atTime.Length == 0
            ? migrated
            : atTime;

        var scopes = matchingLessons.Select(Scope)
            .Distinct()
            .ToArray();
        if (scopes.Length != 1)
        {
            return null;
        }

        return scopes[0];
    }

    public List<PreparedAudienceBucket> PrepareBuckets(
        RemoteLessonInstance[] remoteInstances,
        Dictionary<Uri, string> owners,
        List<RemoteLessonInstance> unresolvedAssessments,
        HashSet<Uri> consumedRemote,
        out HashSet<SessionInstanceKey> reservedSessions)
    {
        var allBuckets = LocalInstances.GroupBy(TopicBucketOf)
            .ToArray();
        var allBucketKeys = allBuckets
            .Select(bucket => bucket.Key)
            .ToHashSet();
        var orphanedMemberValidationOwner = new Dictionary<AudienceTopicBucketKey, AudienceTopicBucketKey>();
        foreach (var bucket in allBuckets)
        {
            foreach (var lesson in bucket)
            {
                foreach (var memberId in SessionMembers(lesson))
                {
                    var memberKey = MemberKey(memberId);
                    if (!allBucketKeys.Contains(memberKey))
                    {
                        orphanedMemberValidationOwner.TryAdd(memberKey, bucket.Key);
                    }
                }
            }
        }

        bool OwnsUnscheduledAssessmentValidation(
            AudienceTopicBucketKey memberKey,
            AudienceTopicBucketKey bucketKey)
        {
            if (memberKey == bucketKey)
            {
                return true;
            }

            if (orphanedMemberValidationOwner.TryGetValue(key: memberKey, value: out var ownerBucket))
            {
                if (ownerBucket == bucketKey)
                {
                    return true;
                }
            }

            return false;
        }

        var preparedBuckets = new List<PreparedAudienceBucket>();
        reservedSessions = [];
        foreach (var audience in allBuckets)
        {
            var bucketScopes = audience.Select(Scope)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var remote = remoteInstances.Where(existing =>
                {
                    if (!owners.TryGetValue(existing.ViewUri, out var owner))
                    {
                        return false;
                    }
                    if (!bucketScopes.Contains(owner))
                    {
                        return false;
                    }

                    if (!consumedRemote.Contains(existing.ViewUri))
                    {
                        return true;
                    }

                    return false;
                })
                .ToArray();
            foreach (var existing in remote)
            {
                consumedRemote.Add(existing.ViewUri);
            }

            if (HasUnresolvedAssessmentConflict(audience, unresolvedAssessments))
            {
                continue;
            }

            var local = audience.ToArray();
            if (!TryResolveBucketAssessmentRules(
                    audience.Key,
                    local,
                    OwnsUnscheduledAssessmentValidation,
                    out var assessmentRules))
            {
                continue;
            }

            var reservation = RegistryAssessments.Reserve(
                local,
                remote,
                assessmentRules.Rules,
                assessmentRules.EligibleSessionsByType);
            foreach (var reservedIndex in reservation.Reserved.Keys)
            {
                var reservedLesson = local[reservedIndex];
                reservedSessions.Add(new SessionInstanceKey(
                    reservedLesson.DateTime,
                    reservedLesson.LessonId));
            }

            preparedBuckets.Add(new PreparedAudienceBucket(
                Local: local,
                Remote: remote,
                Reservation: reservation));
        }

        return preparedBuckets;
    }

    public Func<LessonInstance, int, string?> BuildSessionTopicResolver(
        List<PreparedAudienceBucket> preparedBuckets,
        HashSet<SessionInstanceKey> reservedSessions,
        ILessonTopics lessonTopics)
    {
        var memberTopicIndexes = new Dictionary<MemberTopicSequenceKey, int>();
        var sessionMemberTopicIndexes = new Dictionary<SessionMemberTopicKey, int>();
        var allPreparedSessions = preparedBuckets
            .SelectMany(bucket => bucket.Local)
            .OrderBy(lesson => lesson.DateTime)
            .ThenBy(lesson => lesson.RegistryLessonType)
            .ThenBy(Scope, StringComparer.Ordinal)
            .ToArray();

        foreach (var lesson in allPreparedSessions)
        {
            var sessionKey = new SessionInstanceKey(lesson.DateTime, lesson.LessonId);
            if (reservedSessions.Contains(sessionKey))
            {
                continue;
            }

            var advancedKeys = new HashSet<MemberTopicSequenceKey>();
            foreach (var memberId in SessionMembers(lesson))
            {
                var memberLesson = _schedule.Get(memberId).Lesson;
                var memberKey = MemberKey(memberId);
                var seqKey = new MemberTopicSequenceKey(
                    SourceType: memberLesson.Type,
                    Groups: memberKey.Groups,
                    Partition: memberKey.Partition);
                int nextIndex = memberTopicIndexes.GetValueOrDefault(seqKey);
                sessionMemberTopicIndexes[new SessionMemberTopicKey(sessionKey, memberId)] = nextIndex;
                advancedKeys.Add(seqKey);
            }

            foreach (var seqKey in advancedKeys)
            {
                memberTopicIndexes[seqKey] = memberTopicIndexes.GetValueOrDefault(seqKey) + 1;
            }
        }

        return (lesson, fallbackTopicIndex) =>
        {
            var sessionKey = new SessionInstanceKey(lesson.DateTime, lesson.LessonId);
            foreach (var memberId in SessionMembers(lesson))
            {
                var memberLesson = _schedule.Get(memberId).Lesson;
                var memberKey = MemberKey(memberId);
                int topicIndex = sessionMemberTopicIndexes.TryGetValue(
                    new SessionMemberTopicKey(sessionKey, memberId),
                    out int resolvedIndex)
                    ? resolvedIndex
                    : fallbackTopicIndex;
                var memberTopic = lessonTopics.Get(new AttendanceLookupKey(
                    groups: new FoundGroups
                    {
                        Value = memberKey.Groups,
                        IsWildcard = false,
                    },
                    groupPartition: memberKey.Partition,
                    courseId: _courseId,
                    lessonType: memberLesson.Type,
                    dayIndex: topicIndex,
                    dateTime: lesson.DateTime));
                if (memberTopic is not null)
                {
                    return memberTopic;
                }
            }

            return null;
        };
    }

    private GroupPartitionKey AttendancePartition(LessonData lesson)
    {
        return RegistryLessonRouting.ProjectPartition(_config, _schedule, lesson);
    }

    private AudienceTopicBucketKey MemberKey(AnyLessonId memberId)
    {
        var memberLesson = _schedule.Get(memberId).Lesson;
        return new AudienceTopicBucketKey(
            Groups: _audiences[memberId].Ordered(),
            Partition: AttendancePartition(memberLesson));
    }

    private AudienceTopicBucketKey TopicBucketOf(LessonInstance local)
    {
        return MemberKey(local.LessonId);
    }

    private string MemberScope(LessonInstance local)
    {
        if (local.RegistryLessonType == LessonType.Curs)
        {
            return RegistryLectureAudience.Format(
                _schedule,
                local.LessonId,
                destinationGroups: _group.Groups.Value,
                isCoOccurring: candidateId => _timeline.HasOccurrenceAt(candidateId, local.DateTime));
        }

        var memberKey = MemberKey(local.LessonId);
        return RegistryTopicScope.Format(
            _schedule,
            memberKey.Groups,
            memberKey.Partition);
    }

    private string FormatMergedScope(
        LessonInstance representative,
        LessonInstance[] orderedMembers,
        ImmutableArray<AnyLessonId> memberIds)
    {
        if (orderedMembers.Length == 1)
        {
            return MemberScope(representative);
        }

        if (representative.RegistryLessonType == LessonType.Curs)
        {
            return RegistryLectureAudience.FormatMembers(
                _schedule,
                memberIds,
                destinationGroups: _group.Groups.Value,
                isCoOccurring: candidateId => _timeline.HasOccurrenceAt(candidateId, representative.DateTime));
        }

        return string.Join(
            ", ",
            orderedMembers
                .Select(MemberScope)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal));
    }

    private IEnumerable<string> CollectLegacyLectureScopes(LessonInstance[] rawLocalInstances)
    {
        foreach (var local in rawLocalInstances)
        {
            if (local.RegistryLessonType != LessonType.Curs)
            {
                continue;
            }

            yield return RegistryLectureAudience.Format(
                _schedule,
                local.LessonId,
                destinationGroups: null,
                isCoOccurring: null);
            yield return RegistryLectureAudience.Format(
                _schedule,
                local.LessonId,
                destinationGroups: _group.Groups.Value,
                isCoOccurring: null);
        }
    }

    private bool MatchesLegacyMemberScope(LessonInstance local, string oldScope)
    {
        foreach (var memberId in SessionMembers(local))
        {
            var memberLesson = _schedule.Get(memberId).Lesson;
            var projectedScope = RegistryTopicScope.Format(
                _schedule,
                memberLesson.Groups,
                AttendancePartition(memberLesson));
            if (string.Equals(a: projectedScope, b: oldScope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var rawScope = RegistryTopicScope.Format(
                _schedule,
                memberLesson.Groups,
                memberLesson.GroupPartitionKey);
            if (string.Equals(a: rawScope, b: oldScope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (local.RegistryLessonType == LessonType.Curs)
            {
                var legacyScheduleAudience = RegistryLectureAudience.Format(
                    _schedule,
                    memberId,
                    destinationGroups: null,
                    isCoOccurring: null);
                if (string.Equals(a: legacyScheduleAudience, b: oldScope, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var legacyDestinationAudience = RegistryLectureAudience.Format(
                    _schedule,
                    memberId,
                    destinationGroups: _group.Groups.Value,
                    isCoOccurring: null);
                if (string.Equals(a: legacyDestinationAudience, b: oldScope, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var timelineMemberAudience = RegistryLectureAudience.Format(
                    _schedule,
                    memberId,
                    destinationGroups: _group.Groups.Value,
                    isCoOccurring: candidateId => _timeline.HasOccurrenceAt(candidateId, local.DateTime));
                if (string.Equals(a: timelineMemberAudience, b: oldScope, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private PhysicalSessionKey SessionKeyOf(LessonInstance local)
    {
        var lesson = _schedule.Get(local.LessonId).Lesson;
        var mergeSubGroup = SharedLessonSession.IsMergeableSubGroup(lesson.SubGroup)
            ? SubGroup.All
            : lesson.SubGroup;
        var teachersKey = string.Join(',', lesson.Teachers.Select(id => id.Id));
        return new PhysicalSessionKey(
            DateTime: local.DateTime,
            RegistryLessonType: local.RegistryLessonType,
            Course: lesson.Course,
            Room: lesson.Room,
            Alternative: lesson.Alternative,
            MergeSubGroupKey: mergeSubGroup,
            TeachersKey: teachersKey);
    }

    private bool MemberParticipatesIn(LessonInstance local, AudienceTopicBucketKey memberKey)
    {
        foreach (var memberId in SessionMembers(local))
        {
            if (MemberKey(memberId) == memberKey)
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<RegistryAssessmentRule> FindRulesForMember(AudienceTopicBucketKey memberKey)
    {
        if (memberKey.Groups.IsSingleGroup)
        {
            return RegistryAssessments.Find(
                _config.Assessments,
                _schedule,
                _courseId,
                memberKey.Groups,
                memberKey.Partition);
        }

        var combined = new List<RegistryAssessmentRule>();
        foreach (var parent in memberKey.Groups)
        {
            var singleParent = new LessonGroups { parent };
            var parentRules = RegistryAssessments.Find(
                _config.Assessments,
                _schedule,
                _courseId,
                in singleParent,
                memberKey.Partition);
            combined.AddRange(parentRules);
        }

        return combined;
    }

    private bool TryResolveBucketAssessmentRules(
        AudienceTopicBucketKey bucketKey,
        LessonInstance[] bucketLocal,
        Func<AudienceTopicBucketKey, AudienceTopicBucketKey, bool> ownsUnscheduledValidation,
        out BucketAssessmentRules resolvedRules)
    {
        var memberKeys = new HashSet<AudienceTopicBucketKey> { bucketKey };
        foreach (var lesson in bucketLocal)
        {
            foreach (var memberId in SessionMembers(lesson))
            {
                memberKeys.Add(MemberKey(memberId));
            }
        }

        var candidatesByType = new Dictionary<LessonType, List<MemberAssessmentCandidate>>();
        foreach (var memberKey in memberKeys)
        {
            foreach (var rule in FindRulesForMember(memberKey))
            {
                if (!HasMatchingSessionInBucket(bucketLocal, rule.LessonType, memberKey))
                {
                    continue;
                }

                var applicableDates = new List<DateOnly>();
                foreach (var date in rule.Dates)
                {
                    if (HasMemberSessionOnDate(bucketLocal, rule.LessonType, date, memberKey))
                    {
                        applicableDates.Add(date);
                        continue;
                    }

                    if (!HasMemberSessionOnDate(LocalInstances, rule.LessonType, date, memberKey)
                        && ownsUnscheduledValidation(arg1: memberKey, arg2: bucketKey))
                    {
                        applicableDates.Add(date);
                    }
                }

                if (applicableDates.Count == 0)
                {
                    continue;
                }

                if (!candidatesByType.TryGetValue(rule.LessonType, out var list))
                {
                    list = [];
                    candidatesByType[rule.LessonType] = list;
                }

                var applicableRule = new RegistryAssessmentRule
                {
                    Course = rule.Course,
                    Group = rule.Group,
                    LessonType = rule.LessonType,
                    SubGroup = rule.SubGroup,
                    Specialization = rule.Specialization,
                    Alternative = rule.Alternative,
                    Dates = applicableDates,
                };
                list.Add(new MemberAssessmentCandidate(applicableRule, memberKey));
            }
        }

        var resolved = new List<RegistryAssessmentRule>();
        var eligibleSessionsByType = new Dictionary<LessonType, HashSet<int>>();
        foreach (var pair in candidatesByType)
        {
            var distinctByDates = new List<RegistryAssessmentRule>();
            var contributingMembers = new List<HashSet<AudienceTopicBucketKey>>();
            foreach (var candidate in pair.Value)
            {
                var sortedDates = candidate.Rule.Dates.Order()
                    .ToArray();
                int existingIndex = distinctByDates.FindIndex(existing =>
                    existing.Dates.Order()
                        .SequenceEqual(sortedDates));
                if (existingIndex >= 0)
                {
                    contributingMembers[existingIndex].Add(candidate.Member);
                    continue;
                }

                distinctByDates.Add(candidate.Rule);
                contributingMembers.Add([candidate.Member]);
            }

            if (distinctByDates.Count > 1)
            {
                var conflictLesson = bucketLocal.First(lesson => lesson.RegistryLessonType == pair.Key);
                _diagnostics?.ReportAmbiguousRegistryAssessment(
                    course: _schedule.Get(_courseId).FullName,
                    @group: _group.Groups.Value.ToString(_schedule),
                    date: conflictLesson.DateTime);
                resolvedRules = default;
                return false;
            }

            resolved.Add(distinctByDates[0]);
            eligibleSessionsByType[pair.Key] = SessionsAttendedByAllMembers(
                bucketLocal,
                pair.Key,
                contributingMembers[0]);
        }

        resolvedRules = new BucketAssessmentRules(resolved.ToArray(), eligibleSessionsByType);
        return true;
    }

    private HashSet<int> SessionsAttendedByAllMembers(
        LessonInstance[] bucketLocal,
        LessonType lessonType,
        HashSet<AudienceTopicBucketKey> members)
    {
        var sessions = new HashSet<int>();
        for (int index = 0; index < bucketLocal.Length; index++)
        {
            var lesson = bucketLocal[index];
            if (lesson.RegistryLessonType != lessonType)
            {
                continue;
            }

            if (members.All(member => MemberParticipatesIn(lesson, member)))
            {
                sessions.Add(index);
            }
        }

        return sessions;
    }

    private bool HasMatchingSessionInBucket(
        LessonInstance[] bucketLocal,
        LessonType lessonType,
        AudienceTopicBucketKey memberKey)
    {
        foreach (var lesson in bucketLocal)
        {
            if (lesson.RegistryLessonType != lessonType)
            {
                continue;
            }

            if (MemberParticipatesIn(lesson, memberKey))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasMemberSessionOnDate(
        LessonInstance[] scopeLessons,
        LessonType lessonType,
        DateOnly date,
        AudienceTopicBucketKey memberKey)
    {
        foreach (var lesson in scopeLessons)
        {
            if (lesson.RegistryLessonType != lessonType)
            {
                continue;
            }

            if (DateOnly.FromDateTime(lesson.DateTime) != date)
            {
                continue;
            }

            if (MemberParticipatesIn(lesson, memberKey))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasUnresolvedAssessmentConflict(
        IEnumerable<LessonInstance> audience,
        List<RemoteLessonInstance> unresolvedAssessments)
    {
        foreach (var assessment in unresolvedAssessments)
        {
            foreach (var lesson in audience)
            {
                if (assessment.DateTime.Date != lesson.DateTime.Date)
                {
                    continue;
                }

                if (assessment.LessonType == LessonType.Unspecified
                    || assessment.LessonType == lesson.RegistryLessonType)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static Attendance[]? MergeSessionAttendance(LessonInstance[] lessons)
    {
        Attendance[]? combined = null;
        foreach (var lesson in lessons)
        {
            if (lesson.Attendance is not { } other)
            {
                continue;
            }

            if (combined is null)
            {
                combined = (Attendance[]) other.Clone();
                continue;
            }

            if (other.Length != combined.Length)
            {
                throw new SharedLectureRosterLengthMismatchException(
                    expectedLength: combined.Length,
                    actualLength: other.Length);
            }

            for (int index = 0; index < combined.Length; index++)
            {
                if (combined[index] == Attendance.None)
                {
                    combined[index] = other[index];
                }
                else if (other[index] != Attendance.None && other[index] != combined[index])
                {
                    throw new SharedLectureAttendanceDisagreementException(
                        lesson.DateTime,
                        index);
                }
            }
        }

        return combined;
    }
}
