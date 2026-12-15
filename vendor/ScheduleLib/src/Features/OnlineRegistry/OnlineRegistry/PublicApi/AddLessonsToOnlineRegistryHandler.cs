using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Anton.LayeredData.Retrieval;
using AutoConstructor.Attributes;
using Microsoft.Extensions.Logging;
using ScheduleLib.Builders;
using ScheduleLib.Dates;
using Anton.Utilities;
using ScheduleLib.Parsing;

namespace ScheduleLib.OnlineRegistry;

[AutoConstructor]
public sealed partial class AddLessonsToOnlineRegistryTaskHandler
{
    private readonly record struct MovedLessonTimeKey(DateTime DateTime, LessonType RegistryLessonType);

    private readonly record struct ScannedGroup(
        ScanLessonResult ScanResult,
        Uri AddLessonLink,
        int Generation);

    private readonly record struct AttendanceStreamKey(
        LessonType Type,
        GroupPartitionKey Partition,
        LessonGroups Audience);

    private readonly record struct FallbackSourceRemapKey(
        StudentsLookupKey SourceKey,
        RegistryRosterFallbackAssignment Assignment);

    // TODO:
    // Figure out what to do with this abstraction,
    // because it depends on config from the registry config.
    // Using a mapper could be ok to extract parts of the config.
    private readonly IRegistryErrorHandler _errorHandler;
    private readonly ILogger _logger;

    private readonly ScheduleLookup _lookup;
    private readonly ScheduledDateTimeProvider _dateTimeProvider;

    private readonly Schedule _schedule;
    private readonly DataProvider<BuiltRegistryConfig> _configProvider;
    private readonly DataProvider<LessonChangesConfig> _lessonChangesConfigProvider;

    public readonly record struct RunParams()
    {
        public required IRegistrySyncNavigator Navigator { get; init; }
        public required StudentAttendanceList Attendance { get; init; }
        public bool HasAttendanceSources { get; init; } = true;
        public required ILessonTopics LessonTopics { get; init; }
        public required Semester Semester { get; init; }
        public RegistrySyncDiagnostics? Diagnostics { get; init; }
        public ILessonFilter LessonFilter { get; init; } = ShouldAlwaysProcessLessonFilter.Instance;
    }

    public async Task Run(RunParams p)
    {
        static bool IsRefusedDeletion(RegistrySyncActionKind actionKind, RegistryActionExecutionException error)
        {
            if (actionKind != RegistrySyncActionKind.Delete)
            {
                return false;
            }

            if (error.InnerException is RegistryDeletionRefusedException)
            {
                return true;
            }

            return false;
        }

        static bool IsFormPreparationFailureBeforeSubmission(RegistryActionExecutionException error)
        {
            if (error.SubmissionStarted)
            {
                return false;
            }

            if (error.InnerException is RegistryFormPreparationException)
            {
                return true;
            }

            return false;
        }

        var plan = await Plan(p);
        foreach (var action in plan)
        {
            try
            {
                await action.Execute(CancellationToken.None);
            }
            catch (RegistryActionExecutionException error) when (IsRefusedDeletion(action.Kind, error))
            {
                _logger.LogWarning(
                    "Registry refused deletion of {Course} ({Groups}) on {Date}; skipped without retrying.",
                    action.Course,
                    action.Groups,
                    action.Date);
                p.Diagnostics?.ReportRegistryDeletionRefused(
                    course: action.Course,
                    @group: action.Groups,
                    date: action.Date);
            }
            catch (RegistryActionExecutionException error) when (IsFormPreparationFailureBeforeSubmission(error))
            {
                _logger.LogError(
                    "Registry {Kind} form preparation failed for {Date}",
                    action.Kind.ToLowercaseValue(),
                    action.Date);
            }
        }
    }

    public async Task<IReadOnlyList<RegistrySyncAction>> Plan(
        RunParams p,
        CancellationToken cancellationToken = default,
        bool explicitApply = false)
    {
        var actions = new List<RegistrySyncAction>();
        await PlanGroups(
            p,
            group =>
            {
                actions.AddRange(group);
                return Task.FromResult(true);
            },
            cancellationToken,
            explicitApply);
        return actions;
    }

    /// <summary>
    /// Reconciles one course/group at a time; returning false stops before planning further groups.
    /// When a group has cross-list roster fallback candidates, peer rosters within the same course
    /// may be read to verify uniqueness before invoking the callback for that group.
    /// </summary>
    public async Task PlanGroups(
        RunParams p,
        Func<IReadOnlyList<RegistrySyncAction>, Task<bool>> onGroupPlanned,
        CancellationToken cancellationToken = default,
        bool explicitApply = false)
    {
        var config = _configProvider.Get();
        if (config is null)
        {
            throw new OnlineRegistryNotConfiguredException();
        }

        var lessonChanges = _lessonChangesConfigProvider.Get()?.Changes ?? [];
        var timeline = EffectiveLessonTimeline.Build(
            _schedule,
            _dateTimeProvider,
            p.Semester,
            p.LessonFilter,
            config,
            lessonChanges,
            cancellationToken);
        var boundAttendance = AttendanceScheduleBinder.Bind(
            p.Attendance,
            _schedule,
            timeline,
            config.LabMerges,
            p.Diagnostics);

        var courseLinks = (await p.Navigator.GetCourses(p.Semester))
            .ToArray();
        var coverage = p.Diagnostics is null
            ? null
            : new RegistryTargetCoverage(
                _schedule,
                ExpectedTargets(),
                p.Diagnostics);
        coverage?.ReportMissingCourses(courseLinks.Select(link => link.CourseId)
            .ToHashSet());
        foreach (var courseAssignments in courseLinks.GroupBy(link => link.CourseId))
        {
            // Discover every assignment for this canonical course before routing or submitting.
            var courseLink = courseAssignments.First();
            var destinations = new List<RegistryLessonDestination>();
            var visited = new HashSet<Uri>();
            foreach (var assignment in courseAssignments)
            {
                foreach (var group in await p.Navigator.GetGroups(assignment))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!visited.Add(group.Uri))
                    {
                        continue;
                    }

                    var filter = new LessonSearchFilter(
                        courseLink.CourseId,
                        group.Groups,
                        group.GroupPartition);
                    var parameters = new LessonMatchParams(
                        filter,
                        _lookup,
                        _schedule,
                        _dateTimeProvider.WeeklyDateProvider);
                    var candidates = RegistryLessonRouting.Candidates(config, parameters);
                    var validity = p.LessonFilter.Filter(new(
                        filter,
                        _schedule,
                        candidates.Lessons));
                    if (validity.Decision == LessonValidityDecision.Error)
                    {
                        _errorHandler.LessonsDecidedErroneous(new ErroneousLesson(validity.ErrorContext));
                        p.Diagnostics?.ReportRegistryAssignmentMismatch(
                            course: _schedule.Get(courseLink.CourseId).FullName,
                            @group: group.Groups.Value.ToString(_schedule));
                        continue;
                    }
                    if (validity.Decision == LessonValidityDecision.Skip)
                    {
                        continue;
                    }

                    destinations.Add(new(Group: group, Selection: candidates));
                }
            }

            var routed = RegistryLessonRouting.Prioritize(
                _schedule,
                destinations,
                p.Diagnostics,
                out var hasUnresolvedAudience);
            var baseKnownScopes = BuildCourseKnownScopes(
                _schedule,
                config,
                destinations,
                routed);
            var fallbackPlanner = p.HasAttendanceSources && !hasUnresolvedAudience
                ? RegistryRosterFallback.Create(
                    _schedule,
                    config,
                    courseLink.CourseId,
                    destinations,
                    routed,
                    boundAttendance)
                : null;
            var orderedDestinations = fallbackPlanner is { HasCandidates: true }
                ? RegistryRosterFallback.OrderDestinations(destinations, routed, _schedule)
                : destinations;
            var scannedGroups = new Dictionary<Uri, ScannedGroup>();
            var cachedRosters = new Dictionary<Uri, HtmlStudent[]>();
            var unavailableRosterUris = new HashSet<Uri>();
            int callbackGeneration = 0;

            async Task<ScannedGroup> GetOrScanGroupAsync(Uri groupUri)
            {
                if (scannedGroups.TryGetValue(groupUri, out var cached))
                {
                    if (cached.Generation == callbackGeneration)
                    {
                        return cached;
                    }
                }

                var (scan, addUri) = await QueryExistingLessonInstancesOfGroup(groupUri);
                var result = new ScannedGroup(scan, addUri, callbackGeneration);
                scannedGroups[groupUri] = result;
                cachedRosters[groupUri] = scan.Students;
                return result;
            }

            async Task<HtmlStudent[]?> TryGetPeerRosterAsync(Uri peerUri)
            {
                if (cachedRosters.TryGetValue(peerUri, out var cachedRoster))
                {
                    return cachedRoster;
                }

                if (unavailableRosterUris.Contains(peerUri))
                {
                    return null;
                }

                try
                {
                    var scanned = await GetOrScanGroupAsync(peerUri);
                    return scanned.ScanResult.Students;
                }
                catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException)
                {
                    unavailableRosterUris.Add(peerUri);
                    return null;
                }
            }

            var studentCoverage = new RegistryStudentCoverage(boundAttendance, config.StudentNames);
            var studentCoverageComplete = !hasUnresolvedAudience;
            foreach (var destination in orderedDestinations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group = destination.Group;
                var selection = destination.Selection;
                var audiences = routed[group.Uri];
                var lessons = selection.Lessons.Where(audiences.ContainsKey)
                    .ToList();
                var hasOwnLessons = lessons.Count > 0;
                if (!hasOwnLessons)
                {
                    if (selection.Lessons.Count == 0)
                    {
                        p.Diagnostics?.ReportRegistryPartitionMismatch(
                            course: _schedule.Get(courseLink.CourseId).FullName,
                            @group: group.Groups.Value.ToString(_schedule),
                            partition: group.GroupPartition);
                    }

                    bool canHostFallback = fallbackPlanner is { HasCandidates: true }
                        && fallbackPlanner.HasPotentiallyUncoveredDisjointSourceForHost(
                            group,
                            cachedRosters,
                            unavailableRosterUris);
                    if (!canHostFallback)
                    {
                        continue;
                    }
                }
                var matchedGroupPartition = selection.AttendancePartition;

                var (scanResult, addLessonUri, _) = await GetOrScanGroupAsync(group.Uri);
                if (hasOwnLessons && scanResult.Students.Length == 0)
                {
                    p.Diagnostics?.ReportEmptyRegistryRoster(
                        course: _schedule.Get(courseLink.CourseId).FullName,
                        @group: group.Groups.Value.ToString(_schedule));
                }

                IReadOnlyList<RegistryRosterFallbackAssignment> fallbackAssignments = [];
                if (fallbackPlanner is { HasCandidates: true })
                {
                    fallbackAssignments = await fallbackPlanner.ResolveForHostAsync(
                        group,
                        scanResult.Students,
                        TryGetPeerRosterAsync,
                        unavailableRosterUris,
                        p.Diagnostics);
                }

                if (!hasOwnLessons && fallbackAssignments.Count == 0)
                {
                    continue;
                }

                var destinationActions = new List<RegistrySyncAction>();
                var fallbackMatchedNamesOnHost = new HashSet<Name>(
                    Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer.Instance);
                foreach (var assignment in fallbackAssignments)
                {
                    fallbackMatchedNamesOnHost.UnionWith(assignment.AllowedSourceNames);
                    if (p.HasAttendanceSources)
                    {
                        var routedKey = new StudentsLookupKey(
                            courseId: assignment.Key.CourseId,
                            groups: assignment.Key.Audience,
                            groupPartition: assignment.Key.Partition,
                            lessonType: assignment.Key.LessonType);
                        studentCoverage.ObserveFallbackSourceMatches(routedKey, assignment.AllowedSourceNames);
                    }
                }

                if (hasOwnLessons)
                {
                    PlanOwnDestination(
                        destinationActions,
                        fallbackMatchedNamesOnHost,
                        hasFallbackAssignments: fallbackAssignments.Count > 0);
                }

                if (fallbackAssignments.Count > 0)
                {
                    PlanFallbackDestination(destinationActions, fallbackAssignments);
                }

                bool shouldContinue = await onGroupPlanned(destinationActions);
                callbackGeneration++;
                if (!shouldContinue)
                {
                    return;
                }

                GroupPartitionKey AttendancePartition(LessonData lesson)
                {
                    return RegistryLessonRouting.ProjectPartition(
                        config,
                        _schedule,
                        lesson);
                }

                void PlanOwnDestination(
                    List<RegistrySyncAction> targetActions,
                    HashSet<Name> extraMatchedNames,
                    bool hasFallbackAssignments)
                {
                    foreach (var lessonId in lessons)
                    {
                        var lesson = _schedule.Get(lessonId).Lesson;
                        foreach (var parent in audiences[lessonId])
                        {
                            coverage?.CoverLesson(
                                lessonId,
                                parent,
                                ProjectPartition(lesson, parent),
                                config.GroupMatchRules);
                        }
                    }

                    LessonWithDate[] datedLessons;
                    try
                    {
                        datedLessons = timeline.GetSorted(lessons);
                    }
                    catch (MissingSemesterDateRangeException)
                    {
                        studentCoverageComplete = false;
                        unavailableRosterUris.Add(group.Uri);
                        p.Diagnostics?.ReportMissingScheduleDates(
                            course: _schedule.Get(courseLink.CourseId).FullName,
                            @group: group.Groups.Value.ToString(_schedule));
                        return;
                    }
                    using var lessonsWithTimes = datedLessons.ToRentedBuffer();

                    var remapHelpers = new Dictionary<AttendanceStreamKey, StudentNameRemapHelper>();
                    var attendanceIndexes = new Dictionary<AttendanceStreamKey, int>();
                    using var outputBuffer = new RentedBuffer<LessonInstance>(lessonsWithTimes.Len);
                    var outputBuilder = outputBuffer.Builder();
                    foreach (ref var x in lessonsWithTimes.Span)
                    {
                        var lesson = _schedule.Get(x.LessonId).Lesson;
                        var key = new AttendanceStreamKey(
                            Type: lesson.Type,
                            Partition: AttendancePartition(lesson),
                            Audience: audiences[x.LessonId].Ordered());
                        if (remapHelpers.ContainsKey(key))
                        {
                            continue;
                        }

                        var studentNames = boundAttendance.StudentNames(new StudentsLookupKey(
                            courseId: courseLink.CourseId,
                            groups: key.Audience,
                            groupPartition: key.Partition,
                            lessonType: key.Type));

                        if (p.HasAttendanceSources && studentNames.Count == 0)
                        {
                            p.Diagnostics?.ReportMissingAttendanceSheet(
                                course: _schedule.Get(courseLink.CourseId).FullName,
                                @group: group.Groups.Value.ToString(_schedule),
                                lessonType: key.Type,
                                partition: key.Partition);
                        }

                        remapHelpers[key] = StudentNameRemapHelper.Create(
                            scanResult.Students,
                            studentNames,
                            [],
                            config.StudentNames);
                    }

                    if (p.HasAttendanceSources)
                    {
                        if (remapHelpers.Count != 0)
                        {
                            var membershipKeys = selection.Lessons.Select(id =>
                            {
                                StudentsLookupKey AttendanceKey()
                                {
                                    var lesson = _schedule.Get(id).Lesson;
                                    var audience = new LessonGroups();
                                    foreach (var parent in lesson.Groups.Where(group.Groups.Value.Contains))
                                    {
                                        audience.Add(parent);
                                    }

                                    return new StudentsLookupKey(
                                        audience.Ordered(),
                                        AttendancePartition(lesson),
                                        courseLink.CourseId,
                                        lesson.Type);
                                }

                                return AttendanceKey();
                            });
                            studentCoverage.Observe(
                                scanResult.Students,
                                routedKeys: remapHelpers.Keys.Select(key =>
                                    new StudentsLookupKey(
                                        key.Audience,
                                        key.Partition,
                                        courseLink.CourseId,
                                        key.Type)),
                                membershipKeys: membershipKeys,
                                extraMatchedNames: extraMatchedNames);
                        }
                    }

                    var sourceRemapHelpers = new Dictionary<StudentsLookupKey, StudentNameRemapHelper>();

                    ProcessAll(ref outputBuilder);

                    [SuppressMessage(category: "ReSharper", checkId: "AccessToDisposedClosure")]
                    void ProcessAll(ref SpanBuilder<LessonInstance> outputBuilder)
                    {
                        var sp = lessonsWithTimes.Span;
                        for (int i = 0; i < sp.Length; i++)
                        {
                            var l = _schedule.Get(sp[i].LessonId);
                            var dbLessonType = l.Lesson.Type;
                            var attendanceKey = new AttendanceStreamKey(
                                Type: dbLessonType,
                                Partition: AttendancePartition(l.Lesson),
                                Audience: audiences[sp[i].LessonId].Ordered());
                            var attendanceIndex = attendanceIndexes.GetValueOrDefault(attendanceKey);

                            var registryLessonType = dbLessonType;
                            if (dbLessonType == LessonType.Prelegere)
                            {
                                registryLessonType = LessonType.Curs;
                            }

                            var lessonInstance = MapLesson(
                                x: sp[i],
                                dbLessonType: dbLessonType,
                                registryLessonType: registryLessonType,
                                attendanceIndex: attendanceIndex,
                                remapHelper: remapHelpers[attendanceKey]);
                            outputBuilder.Add(lessonInstance);

                            attendanceIndexes[attendanceKey] = attendanceIndex + 1;
                        }
                    }

                    StudentNameRemapHelper ResolveRemapHelper(
                        AttendanceDayWithNames dayWithNames,
                        StudentNameRemapHelper fallbackHelper)
                    {
                        if (dayWithNames.StudentNames.Count == 0)
                        {
                            return fallbackHelper;
                        }

                        if (dayWithNames.SourceKey is { } sourceKey)
                        {
                            if (!sourceRemapHelpers.TryGetValue(sourceKey, out var cached))
                            {
                                cached = StudentNameRemapHelper.Create(
                                    scanResult.Students,
                                    dayWithNames.StudentNames,
                                    [],
                                    config.StudentNames);
                                sourceRemapHelpers[sourceKey] = cached;
                            }

                            return cached;
                        }

                        return StudentNameRemapHelper.Create(
                            scanResult.Students,
                            dayWithNames.StudentNames,
                            [],
                            config.StudentNames);
                    }

                    [SuppressMessage(category: "ReSharper", checkId: "AccessToDisposedClosure")]
                    LessonInstance MapLesson(
                        in LessonWithDate x,
                        LessonType dbLessonType,
                        LessonType registryLessonType,
                        int attendanceIndex,
                        StudentNameRemapHelper remapHelper)
                    {
                        var lesson = _schedule.Get(x.LessonId);
                        var courseId = lesson.Lesson.Course;

                        var orderedGroups = audiences[x.LessonId].Ordered();
                        var groupPartition = AttendancePartition(lesson.Lesson);
                        var key = new AttendanceLookupKey(
                            groups: new FoundGroups
                            {
                                Value = orderedGroups,
                                IsWildcard = false,
                            },
                            groupPartition: groupPartition,
                            courseId: courseId,
                            lessonType: dbLessonType,
                            dayIndex: attendanceIndex,
                            dateTime: x.DateTime);
                        var dayWithNames = boundAttendance.GetWithNames(key with
                        {
                            ActiveGroups = key.Groups.Value,
                        });
                        var effectiveRemapHelper = ResolveRemapHelper(dayWithNames, remapHelper);

                        var attendanceForHtml = effectiveRemapHelper.RemapToHtml(dayWithNames.Attendance.AsArray());
                        UpdateAttendanceForRegistry(attendanceForHtml, scanResult.Students);

                        return new LessonInstance
                        {
                            DateTime = x.DateTime,
                            LessonId = x.LessonId,
                            Attendance = attendanceForHtml,
                            Topic = null,
                            RegistryLessonType = registryLessonType,
                        };
                    }

                    bool RequiresScopeLabels()
                    {
                        if (hasFallbackAssignments)
                        {
                            return true;
                        }

                        if (group.Groups.IsWildcard)
                        {
                            return true;
                        }

                        if (group.Groups.IsCombined)
                        {
                            return true;
                        }

                        if (!group.Groups.Value.IsSingleGroup)
                        {
                            return true;
                        }

                        bool HasMismatchedLabPartition(AnyLessonId id)
                        {
                            var lesson = _schedule.Get(id).Lesson;
                            if (lesson.Type != LessonType.Lab)
                            {
                                return false;
                            }

                            if (AttendancePartition(lesson) != group.GroupPartition)
                            {
                                return true;
                            }

                            return false;
                        }

                        if (lessons.Any(HasMismatchedLabPartition))
                        {
                            return true;
                        }

                        return false;
                    }

                    var rawLocalInstances = outputBuilder.Complete()
                        .ToArray();
                    var sessionPlanner = new RegistrySessionPlanner(
                        _schedule,
                        config,
                        timeline,
                        courseLink.CourseId,
                        group,
                        audiences,
                        p.Diagnostics,
                        rawLocalInstances,
                        baseKnownScopes);
                    var localInstances = sessionPlanner.LocalInstances;
                    var knownScopes = sessionPlanner.KnownScopes;
                    var foreignScopes = BuildForeignKnownScopes(
                        _schedule,
                        config,
                        destinations,
                        routed,
                        group.Groups.Value);
                    var ownGroupNames = group.Groups.Value
                        .Select(id => _schedule.Get(id).Name)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    bool IsForeignRemoteRow(RemoteLessonInstance remote)
                    {
                        if (RegistryTopicScope.TrySplit(
                                topic: remote.Topic,
                                knownScopes,
                                baseTopic: out _,
                                scope: out var splitScope))
                        {
                            if (sessionPlanner.ResolveScope(remote, splitScope!) is not null)
                            {
                                return false;
                            }
                        }

                        if (RegistryTopicScope.IsForeignScopedTopic(
                                topic: remote.Topic,
                                foreignKnownScopes: foreignScopes,
                                ownKnownScopes: null,
                                ownGroupNames: ownGroupNames))
                        {
                            return true;
                        }

                        return false;
                    }

                    bool HasExistingForeignScopedRemoteRows()
                    {
                        foreach (var remote in scanResult.Lessons)
                        {
                            if (IsForeignRemoteRow(remote))
                            {
                                return true;
                            }
                        }

                        return false;
                    }

                    var labelScopes = RequiresScopeLabels() || HasExistingForeignScopedRemoteRows();

                    var movedLessons = selection.Lessons.Except(lessons)
                        .ToList();
                    var movedTimesByType = new HashSet<MovedLessonTimeKey>();
                    var movedDatesAnyType = new HashSet<DateTime>();
                    if (movedLessons.Count != 0)
                    {
                        LessonWithDate[] movedOccurrences;
                        try
                        {
                            movedOccurrences = timeline.GetOriginalAndEffective(movedLessons);
                        }
                        catch (MissingSemesterDateRangeException)
                        {
                            studentCoverageComplete = false;
                            unavailableRosterUris.Add(group.Uri);
                            p.Diagnostics?.ReportMissingScheduleDates(
                                course: _schedule.Get(courseLink.CourseId).FullName,
                                @group: group.Groups.Value.ToString(_schedule));
                            return;
                        }

                        foreach (var moved in movedOccurrences)
                        {
                            var movedLesson = _schedule.Get(moved.LessonId).Lesson;
                            var movedType = SharedLessonSession.NormalizeRegistryType(movedLesson.Type);
                            movedTimesByType.Add(new MovedLessonTimeKey(moved.DateTime, movedType));
                            movedDatesAnyType.Add(moved.DateTime);
                        }
                    }

                    bool HasSuppressedLectureWithoutLocalLecture()
                    {
                        bool hasSuppressedLecture = movedLessons.Any(id =>
                            SharedLessonSession.NormalizeRegistryType(_schedule.Get(id).Lesson.Type) == LessonType.Curs);
                        if (!hasSuppressedLecture)
                        {
                            return false;
                        }

                        if (localInstances.All(local => local.RegistryLessonType != LessonType.Curs))
                        {
                            return true;
                        }

                        return false;
                    }

                    var protectAllRemoteLectures = HasSuppressedLectureWithoutLocalLecture();

                    bool IsIncludedInReconciliation(RemoteLessonInstance remote)
                    {
                        if (IsForeignRemoteRow(remote))
                        {
                            return false;
                        }

                        var effectiveType = remote.LessonType;
                        if (RegistryTopicScope.TrySplit(
                                topic: remote.Topic,
                                knownScopes,
                                baseTopic: out _,
                                scope: out var scope))
                        {
                            var resolvedScope = sessionPlanner.ResolveScope(remote, scope!);
                            if (resolvedScope is null)
                            {
                                return false;
                            }

                            if (effectiveType == LessonType.Unspecified)
                            {
                                var matchingTypes = localInstances
                                    .Where(local => string.Equals(
                                        a: sessionPlanner.Scope(local),
                                        b: resolvedScope,
                                        StringComparison.OrdinalIgnoreCase))
                                    .Select(local => local.RegistryLessonType)
                                    .Distinct()
                                    .ToArray();
                                if (matchingTypes.Length == 1)
                                {
                                    effectiveType = matchingTypes[0];
                                }
                            }
                        }
                        else if (protectAllRemoteLectures && remote.LessonType == LessonType.Curs)
                        {
                            return false;
                        }

                        bool MatchesMovedLesson()
                        {
                            if (effectiveType == LessonType.Unspecified)
                            {
                                if (movedDatesAnyType.Contains(remote.DateTime))
                                {
                                    return true;
                                }

                                return false;
                            }

                            var key = new MovedLessonTimeKey(remote.DateTime, effectiveType);
                            if (movedTimesByType.Contains(key))
                            {
                                return true;
                            }

                            return false;
                        }

                        if (!MatchesMovedLesson())
                        {
                            return true;
                        }

                        bool MatchesLocalLessonTimeAndType(LessonInstance local)
                        {
                            if (local.DateTime != remote.DateTime)
                            {
                                return false;
                            }

                            if (effectiveType == LessonType.Unspecified)
                            {
                                // Only release an unspecified row on a moved timestamp when a local lesson
                                // of the same type as the moved lesson stays routed here (not a coincident lab).
                                var localKey = new MovedLessonTimeKey(local.DateTime, local.RegistryLessonType);
                                if (movedTimesByType.Contains(localKey))
                                {
                                    return true;
                                }

                                return false;
                            }

                            if (local.RegistryLessonType == effectiveType)
                            {
                                return true;
                            }

                            return false;
                        }

                        if (localInstances.Any(MatchesLocalLessonTimeAndType))
                        {
                            return true;
                        }

                        return false;
                    }

                    // Exclude remote rows demonstrably routed to another destination (labs or lectures),
                    // protecting their existing topics and attendance from deletion or cross-type overwrite.
                    var remoteInstances = scanResult.Lessons.Where(IsIncludedInReconciliation)
                        .OrderBy(remote => remote.DateTime)
                        .ToArray();
                    ReconcileAndAppendActions(
                        sessionPlanner: sessionPlanner,
                        knownScopes: knownScopes,
                        remoteInstances: remoteInstances,
                        labelScopes: labelScopes,
                        reportedPartition: matchedGroupPartition,
                        targetActions: targetActions);
                }

                // Undated sheets bind columns by position in the full attendance stream,
                // so lessons covered by their primary roster still occupy their columns.
                Dictionary<RegistryRosterFallbackKey, Dictionary<OccurrenceIdentity, int>> IndexAttendanceStreams(
                    IReadOnlyList<RegistryRosterFallbackAssignment> assignments)
                {
                    var indexes = new Dictionary<RegistryRosterFallbackKey, Dictionary<OccurrenceIdentity, int>>();
                    foreach (var assignment in assignments)
                    {
                        if (indexes.ContainsKey(assignment.Key))
                        {
                            continue;
                        }

                        var streamOccurrences = timeline.GetSorted(assignment.AttendanceStreamLessons);
                        var indexByOccurrence = new Dictionary<OccurrenceIdentity, int>(streamOccurrences.Length);
                        for (int index = 0; index < streamOccurrences.Length; index++)
                        {
                            var occurrence = streamOccurrences[index];
                            indexByOccurrence.TryAdd(
                                new OccurrenceIdentity(occurrence.LessonId, occurrence.DateTime),
                                index);
                        }

                        indexes[assignment.Key] = indexByOccurrence;
                    }

                    return indexes;
                }

                void PlanFallbackDestination(
                    List<RegistrySyncAction> targetActions,
                    IReadOnlyList<RegistryRosterFallbackAssignment> assignments)
                {
                    var fallbackAudiences = new Dictionary<AnyLessonId, LessonGroups>();
                    var assignmentByLesson = new Dictionary<AnyLessonId, RegistryRosterFallbackAssignment>();
                    var fallbackLessons = new List<AnyLessonId>();
                    foreach (var assignment in assignments)
                    {
                        foreach (var lessonId in assignment.Lessons)
                        {
                            if (fallbackAudiences.TryAdd(lessonId, assignment.Key.Audience))
                            {
                                assignmentByLesson[lessonId] = assignment;
                                fallbackLessons.Add(lessonId);
                            }
                        }
                    }

                    fallbackLessons.Sort((a, b) =>
                    {
                        int regCompare = a.Regularity.CompareTo(b.Regularity);
                        if (regCompare != 0)
                        {
                            return regCompare;
                        }

                        return a.Id.CompareTo(b.Id);
                    });

                    LessonWithDate[] datedFallback;
                    Dictionary<RegistryRosterFallbackKey, Dictionary<OccurrenceIdentity, int>> attendanceStreamIndexes;
                    try
                    {
                        datedFallback = timeline.GetSorted(fallbackLessons);
                        attendanceStreamIndexes = IndexAttendanceStreams(assignments);
                    }
                    catch (MissingSemesterDateRangeException)
                    {
                        return;
                    }

                    using var fallbackWithTimes = datedFallback.ToRentedBuffer();
                    var fallbackRemapHelpers = new Dictionary<RegistryRosterFallbackAssignment, StudentNameRemapHelper>();
                    var fallbackSourceRemapHelpers = new Dictionary<FallbackSourceRemapKey, StudentNameRemapHelper>();
                    using var fallbackBuffer = new RentedBuffer<LessonInstance>(fallbackWithTimes.Len);
                    var fallbackBuilder = fallbackBuffer.Builder();

                    foreach (var assignment in assignments)
                    {
                        var studentNames = boundAttendance.StudentNames(new StudentsLookupKey(
                            courseId: assignment.Key.CourseId,
                            groups: assignment.Key.Audience,
                            groupPartition: assignment.Key.Partition,
                            lessonType: assignment.Key.LessonType));
                        fallbackRemapHelpers[assignment] = StudentNameRemapHelper.Create(
                            scanResult.Students,
                            studentNames,
                            [],
                            config.StudentNames,
                            matchedNames: null,
                            allowedSourceNames: assignment.AllowedSourceNames,
                            excludeExpelled: true);
                    }

                    [SuppressMessage(category: "ReSharper", checkId: "AccessToDisposedClosure")]
                    void BuildFallbackInstances(ref SpanBuilder<LessonInstance> builder)
                    {
                        var sp = fallbackWithTimes.Span;
                        for (int i = 0; i < sp.Length; i++)
                        {
                            var occurrence = sp[i];
                            var assignment = assignmentByLesson[occurrence.LessonId];
                            var dbLessonType = assignment.Key.LessonType;
                            var occurrenceIdentity = new OccurrenceIdentity(occurrence.LessonId, occurrence.DateTime);
                            var attendanceIndex = attendanceStreamIndexes[assignment.Key][occurrenceIdentity];
                            var registryLessonType = SharedLessonSession.NormalizeRegistryType(dbLessonType);

                            var lookupKey = new AttendanceLookupKey(
                                groups: new FoundGroups
                                {
                                    Value = assignment.Key.Audience,
                                    IsWildcard = false,
                                },
                                groupPartition: assignment.Key.Partition,
                                courseId: assignment.Key.CourseId,
                                lessonType: dbLessonType,
                                dayIndex: attendanceIndex,
                                dateTime: occurrence.DateTime);
                            var dayWithNames = boundAttendance.GetWithNames(lookupKey with
                            {
                                ActiveGroups = lookupKey.Groups.Value,
                            });

                            StudentNameRemapHelper effectiveHelper;
                            if (dayWithNames.StudentNames.Count == 0)
                            {
                                effectiveHelper = fallbackRemapHelpers[assignment];
                            }
                            else if (dayWithNames.SourceKey is { } sourceKey)
                            {
                                var cacheKey = new FallbackSourceRemapKey(sourceKey, assignment);
                                if (!fallbackSourceRemapHelpers.TryGetValue(cacheKey, out effectiveHelper))
                                {
                                    effectiveHelper = StudentNameRemapHelper.Create(
                                        scanResult.Students,
                                        dayWithNames.StudentNames,
                                        [],
                                        config.StudentNames,
                                        matchedNames: null,
                                        allowedSourceNames: assignment.AllowedSourceNames,
                                        excludeExpelled: true);
                                    fallbackSourceRemapHelpers[cacheKey] = effectiveHelper;
                                }
                            }
                            else
                            {
                                effectiveHelper = StudentNameRemapHelper.Create(
                                    scanResult.Students,
                                    dayWithNames.StudentNames,
                                    [],
                                    config.StudentNames,
                                    matchedNames: null,
                                    allowedSourceNames: assignment.AllowedSourceNames,
                                    excludeExpelled: true);
                            }

                            var attendanceForHtml = effectiveHelper.RemapToHtml(dayWithNames.Attendance.AsArray());
                            UpdateAttendanceForRegistry(attendanceForHtml, scanResult.Students);
                            builder.Add(new LessonInstance
                            {
                                DateTime = occurrence.DateTime,
                                LessonId = occurrence.LessonId,
                                Attendance = attendanceForHtml,
                                Topic = null,
                                RegistryLessonType = registryLessonType,
                            });
                        }
                    }

                    BuildFallbackInstances(ref fallbackBuilder);
                    var fallbackRawLocal = fallbackBuilder.Complete()
                        .ToArray();
                    var fallbackSessionPlanner = new RegistrySessionPlanner(
                        _schedule,
                        config,
                        timeline,
                        courseLink.CourseId,
                        group,
                        fallbackAudiences,
                        p.Diagnostics,
                        fallbackRawLocal,
                        baseKnownScopes);
                    var fallbackKnownScopes = fallbackSessionPlanner.KnownScopes;

                    // Fallback reconciliation only sees remote rows explicitly carrying a fallback scope;
                    // unscoped rows, own rows, and retired scopes are never adopted or deleted here.
                    var fallbackRemoteInstances = scanResult.Lessons
                        .Where(remote =>
                        {
                            if (!RegistryTopicScope.TrySplit(
                                    topic: remote.Topic,
                                    fallbackKnownScopes,
                                    baseTopic: out _,
                                    scope: out var scope))
                            {
                                return false;
                            }

                            if (fallbackSessionPlanner.ResolveScope(remote, scope!) is not null)
                            {
                                return true;
                            }

                            return false;
                        })
                        .OrderBy(remote => remote.DateTime)
                        .ToArray();

                    ReconcileAndAppendActions(
                        sessionPlanner: fallbackSessionPlanner,
                        knownScopes: fallbackKnownScopes,
                        remoteInstances: fallbackRemoteInstances,
                        labelScopes: true,
                        requireScopeLabel: true,
                        reportedPartition: GroupPartitionKey.All,
                        targetActions: targetActions);
                }

                void ReconcileAndAppendActions(
                    RegistrySessionPlanner sessionPlanner,
                    string[] knownScopes,
                    RemoteLessonInstance[] remoteInstances,
                    bool labelScopes,
                    GroupPartitionKey reportedPartition,
                    List<RegistrySyncAction> targetActions,
                    bool requireScopeLabel = false)
                {
                    var localInstances = sessionPlanner.LocalInstances;
                    var unresolvedAssessments = new List<RemoteLessonInstance>();
                    var inferredTypes = new Dictionary<Uri, LessonType>();
                    var owners = RegistryScopeReconciliation.Assign(
                        _schedule,
                        localInstances,
                        remoteInstances,
                        knownScopes,
                        sessionPlanner.Scope,
                        config.EquationCommandsDerivation,
                        unresolvedAssessments.Add,
                        sessionPlanner.ResolveScope,
                        inferredTypes);
                    foreach (var assessment in unresolvedAssessments)
                    {
                        p.Diagnostics?.ReportAmbiguousRegistryAssessment(
                            course: _schedule.Get(courseLink.CourseId).FullName,
                            @group: group.Groups.Value.ToString(_schedule),
                            date: assessment.DateTime);
                    }

                    var missingTopics = 0;
                    var equationCommands = new List<LessonEquationCommand>();
                    var consumedRemote = new HashSet<Uri>();
                    var preparedBuckets = sessionPlanner.PrepareBuckets(
                        remoteInstances,
                        owners,
                        unresolvedAssessments,
                        consumedRemote,
                        out var reservedSessions);
                    var resolveSessionTopic = sessionPlanner.BuildSessionTopicResolver(
                        preparedBuckets,
                        reservedSessions,
                        p.LessonTopics);

                    foreach (var bucket in preparedBuckets)
                    {
                        var arrangedAudience = RegistryAssessments.AssignRegularTopics(
                            bucket.Local,
                            bucket.Reservation,
                            resolveSessionTopic,
                            sessionPlanner.TopicGroups);
                        missingTopics += arrangedAudience.Local.Count(lesson => string.IsNullOrWhiteSpace(lesson.Topic));
                        var labelledLocal = arrangedAudience.Local.Select(lesson =>
                            {
                                if (labelScopes)
                                {
                                    var scope = sessionPlanner.Scope(lesson);
                                    var labelledTopic = requireScopeLabel && string.IsNullOrWhiteSpace(lesson.Topic)
                                        ? $"({scope})"
                                        : RegistryTopicScope.Append(
                                            topic: lesson.Topic,
                                            scope: scope,
                                            knownScopes);
                                    return lesson with
                                    {
                                        Topic = labelledTopic,
                                    };
                                }

                                return lesson;
                            })
                            .ToArray();
                        var collection =
                            RegistryScopeReconciliation.Derive(
                                _schedule,
                                labelledLocal,
                                arrangedAudience.Remote,
                                owners,
                                sessionPlanner.Scope,
                                config.EquationCommandsDerivation,
                                inferredTypes);
                        equationCommands.AddRange(collection);
                    }

                    // Unowned ordinary extras retain the configured policy; assessments are protected.
                    equationCommands.AddRange(remoteInstances.Where(remote => !consumedRemote.Contains(remote.ViewUri)
                            && !RegistryAssessmentTopics.IsAssessment(remote.Topic))
                        .Select(LessonEquationCommand.Delete));
                    if (missingTopics != 0)
                    {
                        p.Diagnostics?.ReportMissingLessonTopics(
                            course: _schedule.Get(courseLink.CourseId).FullName,
                            @group: group.Groups.Value.ToString(_schedule),
                            count: missingTopics,
                            partition: reportedPartition);
                    }

                    foreach (var command in equationCommands)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (config.CommandProcessingConfig.HasLog(command.Type)
                            || config.CommandProcessingConfig.HasDryRun(command.Type))
                        {
                            DateTime ReportedLessonDate()
                            {
                                if (command.HasAll)
                                {
                                    return command.Local.DateTime;
                                }
                                return command.Remote.DateTime;
                            }

                            var commandName = command.Type.ToString();
                            var dateTime = ReportedLessonDate();
                            var dateString = dateTime.ToString("dd.MM.yy");
                            var lessonName = _schedule.Get(courseLink.CourseId).FullName;
                            var groupName = group.Groups.Value.ToString(_schedule);
                            LessonType lessonType;
                            if (command.HasAll)
                            {
                                lessonType = _schedule.Get(command.Local.LessonId).Lesson.Type;
                            }
                            else
                            {
                                lessonType = command.Remote.LessonType;
                            }
                            LogCommandBeforeExecution(
                                CommandName: commandName,
                                DateString: dateString,
                                LessonName: lessonName,
                                GroupName: groupName,
                                lessonType);
                        }
                        var date = command.HasAll ? command.Local.DateTime : command.Remote.DateTime;

                        bool IsProcessingEnabled()
                        {
                            if (!config.CommandProcessingConfig.HasProcess(command.Type))
                            {
                                return false;
                            }

                            if (!config.CommandProcessingConfig.HasDryRun(command.Type))
                            {
                                return true;
                            }

                            return false;
                        }

                        var enabled = explicitApply || IsProcessingEnabled();
                        string? omission = enabled ? null : "Disabled by configured processing flags.";
                        if (command.Type == LessonEquationCommandType.Delete)
                        {
                            var policy = _errorHandler.ExtraLessonInstanceFound(date);
                            if (policy != ExtraLessonInstanceAction.Delete)
                            {
                                enabled = false;
                                omission = policy == ExtraLessonInstanceAction.LeaveAlone
                                    ? "Extra lesson left alone by configured policy."
                                    : "DeleteWithoutDataLoss is unsupported; extra lesson omitted.";
                            }
                        }
                        var captured = command;

                        string? ReportedLessonTopic()
                        {
                            if (command.HasAll)
                            {
                                return command.Local.Topic;
                            }
                            return command.Remote.Topic;
                        }

                        int? ReportedAttendanceCount()
                        {
                            if (command.HasAll)
                            {
                                return command.Local.Attendance?.Length;
                            }
                            return command.Remote.Attendance.Length;
                        }

                        var actionKind = command.Type switch
                        {
                            LessonEquationCommandType.Create => RegistrySyncActionKind.Create,
                            LessonEquationCommandType.Update => RegistrySyncActionKind.Update,
                            LessonEquationCommandType.Delete => RegistrySyncActionKind.Delete,
                            _ => throw new ArgumentOutOfRangeException(
                                nameof(command.Type),
                                command.Type,
                                null),
                        };

                        var courseName = _schedule.Get(courseLink.CourseId).FullName;
                        var groupNames = group.Groups.Value.ToString(_schedule);
                        var topic = ReportedLessonTopic();
                        var attendanceCount = ReportedAttendanceCount();
                        targetActions.Add(new(
                            kind: actionKind,
                            destination: group.Uri.ToString(),
                            course: courseName,
                            groups: groupNames,
                            date,
                            topic: topic,
                            attendanceCount,
                            enabled,
                            omission: omission,
                            async token =>
                            {
                                token.ThrowIfCancellationRequested();
                                await RegistryActionGuard.Run(onSubmissionStarted => HandleCommand(
                                        captured,
                                        addLessonUri,
                                        scanResult.Students,
                                        onSubmissionStarted)
                                    .AsTask());
                            }));
                    }
                }
            }

            if (p.HasAttendanceSources && studentCoverageComplete)
            {
                studentCoverage.Report(
                    _schedule,
                    courseLink.CourseId,
                    p.Diagnostics);
            }

            coverage?.ReportMissingGroups(courseLink.CourseId);
        }

        IEnumerable<RegistryExpectedTarget> ExpectedTargets()
        {
            foreach (var lesson in _schedule.EnumerateAllLessons())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ids = new List<AnyLessonId> { lesson.Id };
                var filter = new LessonSearchFilter(
                    lesson.Lesson.Course,
                    new FoundGroups
                    {
                        Value = lesson.Lesson.Groups,
                        IsWildcard = lesson.Lesson.Groups.Count > 1,
                    },
                    lesson.Lesson.GroupPartitionKey);
                var validity = p.LessonFilter.Filter(new(
                    filter,
                    _schedule,
                    ids));

                if (validity.Decision is LessonValidityDecision.Skip or LessonValidityDecision.Error || ids.Count == 0)
                {
                    continue;
                }

                bool hasDates;
                try
                {
                    hasDates = timeline.HasAnyOccurrence(ids);
                }
                catch (MissingSemesterDateRangeException)
                {
                    p.Diagnostics?.ReportMissingScheduleDates(
                        course: _schedule.Get(lesson.Lesson.Course).FullName,
                        @group: lesson.Lesson.Groups.ToString(_schedule));
                    continue;
                }
                if (!hasDates)
                {
                    continue;
                }

                foreach (var parent in lesson.Lesson.Groups)
                {
                    yield return new(
                        lesson.Lesson.Course,
                        parent,
                        ProjectPartition(lesson.Lesson, parent));
                }
            }
        }

        GroupPartitionKey ProjectPartition(LessonData lesson, GroupId parent)
        {
            var isNotSingleGroupLab = lesson.Type != LessonType.Lab || !lesson.Groups.IsSingleGroup;

            if (isNotSingleGroupLab)
            {
                return lesson.GroupPartitionKey;
            }

            var merge = RegistryLabMerges.Find(
                config.LabMerges,
                _schedule,
                lesson.Course,
                new LessonGroups { parent },
                GroupPartitionKey.All);
            if (merge is not null)
            {
                return GroupPartitionKey.All;
            }

            return lesson.GroupPartitionKey;
        }

        async ValueTask HandleCommand(
            LessonEquationCommand command,
            Uri addLessonUri,
            HtmlStudent[] expectedStudents,
            Action markSubmission)
        {
            switch (command.Type)
            {
                case LessonEquationCommandType.Create:
                    {
                        await Create(command.Local);
                        break;
                    }
                case LessonEquationCommandType.Update:
                    {
                        await Update(
                            command.Remote.EditUri,
                            command.Local);
                        break;
                    }
                case LessonEquationCommandType.Delete:
                    {
                        await Delete(command.Remote.ViewUri, markSubmission);
                        break;
                    }
                default:
                    {
                        Debug.Fail("Unreachable");
                        break;
                    }
            }


            async Task Update(Uri editUri, LessonInstance lessonInstance)
            {
                await CreateOrUpdate1(
                    editUri,
                    lessonInstance,
                    expectedStudents,
                    markSubmission);
            }

            async Task Create(LessonInstance lessonInstance)
            {
                await CreateOrUpdate1(
                    addLessonUri,
                    lessonInstance,
                    expectedStudents,
                    markSubmission);
            }
        }

        async Task CreateOrUpdate(
            Uri uri,
            LessonInstance lesson,
            Schedule schedule,
            HtmlStudent[] expectedStudents,
            Action markSubmission)
        {
            var doc = await p.Navigator.GetHtml(uri);
            try
            {
                HtmlSearch.UpdateForm(new()
                {
                    Document = doc,
                    Lesson = lesson,
                    Schedule = schedule,
                    ExpectedStudents = expectedStudents,
                });
            }
            catch (InvalidOperationException error)
            {
                throw new RegistryFormPreparationException(error);
            }
            await p.Navigator.SubmitLesson(doc, markSubmission);
        }

        Task CreateOrUpdate1(
            Uri uri,
            LessonInstance lesson,
            HtmlStudent[] expectedStudents,
            Action markSubmission)
        {
            // ReSharper disable once AccessToDisposedClosure
            return CreateOrUpdate(
                uri,
                lesson,
                _schedule,
                expectedStudents,
                markSubmission);
        }

        async Task Delete(Uri detailsUri, Action markSubmission)
        {
            var doc = await p.Navigator.GetHtml(detailsUri);
            await p.Navigator.SubmitDelete(doc, markSubmission);
        }

        async Task<(ScanLessonResult ScanResult, Uri AddLessonLink)> QueryExistingLessonInstancesOfGroup(
            Uri groupUri)
        {
            var doc = await p.Navigator.GetHtml(groupUri);
            var addLessonLink = HtmlSearch.ScanForLessonAddLink(doc);
            var lessons = await HtmlSearch.ScanLessonsDocumentForLessonInstances(new()
            {
                Document = doc,
                ErrorHandler = _errorHandler,
                GetAddLessonDocument = () =>
                {
                    var t = p.Navigator.GetHtml(addLessonLink);
                    return t;
                },
            });
            return (lessons, addLessonLink);
        }
    }

    private static string[] BuildCourseKnownScopes(
        Schedule schedule,
        BuiltRegistryConfig config,
        IReadOnlyList<RegistryLessonDestination> destinations,
        IReadOnlyDictionary<Uri, Dictionary<AnyLessonId, LessonGroups>> routed)
    {
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in destinations)
        {
            foreach (var id in candidate.Selection.Lessons)
            {
                var lesson = schedule.Get(id).Lesson;
                var projected = RegistryLessonRouting.ProjectPartition(config, schedule, lesson);
                scopes.Add(RegistryTopicScope.Format(schedule, lesson.Groups, projected));
                scopes.Add(RegistryTopicScope.Format(schedule, lesson.Groups, lesson.GroupPartitionKey));
            }

            foreach (var entry in routed[candidate.Group.Uri])
            {
                var lessonData = schedule.Get(entry.Key).Lesson;
                var partition = RegistryLessonRouting.ProjectPartition(config, schedule, lessonData);
                scopes.Add(RegistryTopicScope.Format(schedule, entry.Value, partition));
            }
        }

        return scopes.ToArray();
    }

    private static string[] BuildForeignKnownScopes(
        Schedule schedule,
        BuiltRegistryConfig config,
        IReadOnlyList<RegistryLessonDestination> destinations,
        IReadOnlyDictionary<Uri, Dictionary<AnyLessonId, LessonGroups>> routed,
        LessonGroups hostGroups)
    {
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in destinations)
        {
            foreach (var entry in routed[candidate.Group.Uri])
            {
                if (SharesAnyGroup(left: hostGroups, right: entry.Value))
                {
                    continue;
                }

                var lessonData = schedule.Get(entry.Key).Lesson;
                if (SharesAnyGroup(left: hostGroups, right: lessonData.Groups))
                {
                    continue;
                }

                var partition = RegistryLessonRouting.ProjectPartition(config, schedule, lessonData);
                scopes.Add(RegistryTopicScope.Format(schedule, entry.Value, partition));
                scopes.Add(RegistryTopicScope.Format(schedule, lessonData.Groups, partition));
            }
        }

        return scopes.ToArray();

        static bool SharesAnyGroup(LessonGroups left, LessonGroups right)
        {
            foreach (var id in left)
            {
                if (right.Contains(id))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal static void UpdateAttendanceForRegistry(Attendance[] attendanceForHtml, HtmlStudent[] students)
    {
        for (int index = 0; index < attendanceForHtml.Length; index++)
        {
            ref var a = ref attendanceForHtml[index];
            if (students[index].IsExpelled)
            {
                a = Attendance.None;
                continue;
            }
            a = a switch
            {
                Attendance.Grade => throw new UnsupportedGradeAttendanceUpdateException(),
                Attendance.NotApplicable => Attendance.Present,
                _ => a,
            };
        }
    }

    [LoggerMessage(LogLevel.Information, "{CommandName}: {DateString} - {LessonName} ({GroupName} {LessonType})")]
    partial void LogCommandBeforeExecution(
        string CommandName,
        string DateString,
        string LessonName,
        string GroupName,
        LessonType LessonType);
}
