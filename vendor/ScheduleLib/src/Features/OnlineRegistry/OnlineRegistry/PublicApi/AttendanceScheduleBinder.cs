using System.Collections.Immutable;
using Anton.Utilities;

namespace ScheduleLib.OnlineRegistry;

internal static class AttendanceScheduleBinder
{
    private readonly record struct EffectiveSlot(
        DateTime DateTime,
        LessonType RegistryType,
        LessonType OriginalType);

    private readonly record struct EffectiveSlotKey(
        DateTime DateTime,
        LessonType RegistryType);

    private readonly record struct SheetColumn(
        int ColumnIndex,
        AttendanceDate Date,
        LessonType TypeConstraint);

    private readonly record struct BoundSubgroupSource(
        StudentsLookupKey SourceKey,
        StudentAttendanceList.BetterAttendances Bound);

    private readonly record struct SplitColumnOwner(
        int SliceIndex,
        int SliceColumnIndex);

    private readonly record struct SplitSheetColumn(
        int WorksheetColumnIndex,
        AttendanceDate Date,
        LessonType LessonType,
        SplitColumnOwner Owner);

    private readonly record struct SingleDateBindingContext(
        List<EffectiveSlot> DaySlots,
        List<SheetColumn> DayColumns,
        List<int> UntimedColumnPositions,
        List<int> FreeSlotIndices,
        Dictionary<int, int> PinnedSlotByColumnPos);

    internal static StudentAttendanceList Bind(
        StudentAttendanceList rawAttendance,
        Schedule schedule,
        EffectiveLessonTimeline timeline,
        IReadOnlyList<RegistryLabMergeRule> labMerges,
        RegistrySyncDiagnostics? diagnostics)
    {
        var boundMap = new Dictionary<StudentsLookupKey, StudentAttendanceList.BetterAttendances>();
        var datedEntries = new List<KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances>>();

        foreach (var entry in rawAttendance)
        {
            if (entry.Value.Dates is null)
            {
                boundMap[entry.Key] = entry.Value;
                continue;
            }

            if (entry.Value.IsLabMergeProjection)
            {
                // Dated lab-merge projections are rebuilt after binding each canonical subgroup sheet.
                continue;
            }

            datedEntries.Add(entry);
        }

        if (datedEntries.Count == 0)
        {
            return rawAttendance;
        }

        var mergedSubgroupSources = new Dictionary<StudentsLookupKey, List<BoundSubgroupSource>>();
        var mixedEntries = new List<KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances>>();
        var typedEntries = new List<KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances>>();

        foreach (var entry in datedEntries)
        {
            if (entry.Key.LessonType == LessonType.None)
            {
                mixedEntries.Add(entry);
            }
            else
            {
                typedEntries.Add(entry);
            }
        }

        // Bind explicit single-type sheets first so they take precedence over mixed sheets.
        var splitSheetGroups = new Dictionary<int, List<KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances>>>();
        foreach (var entry in typedEntries)
        {
            if (entry.Value.SourceSheetId is { } sourceSheetId)
            {
                if (!splitSheetGroups.TryGetValue(sourceSheetId, out var groupList))
                {
                    groupList = [];
                    splitSheetGroups[sourceSheetId] = groupList;
                }

                groupList.Add(entry);
                continue;
            }

            BindTypedEntry(entry);
        }

        foreach (var splitGroup in splitSheetGroups.Values)
        {
            if (splitGroup.Count == 1)
            {
                BindTypedEntry(splitGroup[0]);
                continue;
            }

            BindSplitDatedSheetGroup(splitGroup);
        }

        var dedicatedKeys = boundMap
            .Where(pair => !pair.Value.IsLabMergeProjection)
            .Select(pair => pair.Key)
            .ToHashSet();

        foreach (var entry in mixedEntries)
        {
            var allSlots = ResolveMixedOrSplitSlots(
                entry.Key,
                out bool isLabSubgroupMerge,
                out var mergedLabPartition);
            var labTargetPartition = isLabSubgroupMerge
                ? mergedLabPartition
                : entry.Key.GroupPartition;
            var slots = FilterOutTypesCoveredByDedicatedSheets(
                schedule,
                entry.Key,
                entry.Value,
                allSlots,
                dedicatedKeys,
                labTargetPartition,
                isMergedLabSubgroupSheet: isLabSubgroupMerge);
            var boundBySlot = BindColumnsToSlots(
                schedule,
                entry.Key,
                entry.Value,
                slots,
                diagnostics,
                isMergedLabSubgroupSheet: isLabSubgroupMerge);

            var coveredTypes = slots
                .Select(slot => slot.OriginalType)
                .Distinct()
                .ToArray();

            foreach (var coveredType in coveredTypes)
            {
                var typedKey = entry.Key with
                {
                    LessonType = coveredType,
                };
                var normalizedCovered = SharedLessonSession.NormalizeRegistryType(coveredType);
                var effectivePartition = normalizedCovered == LessonType.Lab
                    ? labTargetPartition
                    : entry.Key.GroupPartition;
                if (boundMap.ContainsKey(typedKey)
                    || IsTypeCoveredByDedicatedSheet(
                        entry.Key,
                        normalizedCovered,
                        effectivePartition,
                        dedicatedKeys))
                {
                    continue;
                }

                var filteredBound = ProjectBoundColumnsForType(boundBySlot, normalizedCovered);
                var published = entry.Value with
                {
                    BoundColumnsByOccurrence = filteredBound,
                };
                boundMap[typedKey] = published;

                if (isLabSubgroupMerge && normalizedCovered == LessonType.Lab)
                {
                    AddMergedSubgroupSource(typedKey, mergedLabPartition, published);
                }
            }
        }

        // Compose bound canonical subgroup sheets into whole-group merged lab targets.
        foreach (var mergeEntry in mergedSubgroupSources)
        {
            if (HasOrdinalSubgroupConflict(mergeEntry.Key))
            {
                throw new MixedLabAttendanceSourcesException();
            }

            if (boundMap.TryGetValue(mergeEntry.Key, out var existing))
            {
                if (existing.IsLabMergeProjection && existing.Dates is null)
                {
                    throw new MixedLabAttendanceSourcesException();
                }

                continue;
            }

            var orderedSources = mergeEntry.Value
                .OrderBy(source => source.SourceKey.GroupPartition.SubGroup.Value, StringComparer.Ordinal)
                .Select(source => source.Bound)
                .ToArray();
            boundMap[mergeEntry.Key] = ComposeBoundSubgroupSheets(orderedSources);
        }

        return new StudentAttendanceList(boundMap);

        void AddMergedSubgroupSource(
            StudentsLookupKey sourceKey,
            GroupPartitionKey mergedPartition,
            StudentAttendanceList.BetterAttendances bound)
        {
            var targetKey = sourceKey with
            {
                GroupPartition = mergedPartition,
            };
            if (!mergedSubgroupSources.TryGetValue(targetKey, out var sources))
            {
                sources = [];
                mergedSubgroupSources[targetKey] = sources;
            }

            sources.Add(new BoundSubgroupSource(sourceKey, bound));
        }

        bool HasOrdinalSubgroupConflict(StudentsLookupKey targetKey)
        {
            foreach (var existingEntry in boundMap)
            {
                if (existingEntry.Value.Dates is not null)
                {
                    continue;
                }

                if (!AttendanceLabMerges.TryDestination(
                        schedule,
                        labMerges,
                        existingEntry.Key,
                        out var destPartition))
                {
                    continue;
                }

                var projectedKey = existingEntry.Key with
                {
                    GroupPartition = destPartition,
                };
                if (projectedKey == targetKey)
                {
                    return true;
                }
            }

            return false;
        }

        EffectiveSlot[] ResolveMixedOrSplitSlots(
            StudentsLookupKey key,
            out bool isLabSubgroupMerge,
            out GroupPartitionKey mergedLabPartition)
        {
            var labKey = key with
            {
                LessonType = LessonType.Lab,
            };
            isLabSubgroupMerge = AttendanceLabMerges.TryDestination(
                schedule,
                labMerges,
                labKey,
                out mergedLabPartition);
            var labTargetPartition = isLabSubgroupMerge
                ? mergedLabPartition
                : key.GroupPartition;
            return ResolveEffectiveSlots(
                schedule,
                timeline,
                key,
                defaultPartition: key.GroupPartition,
                labPartition: labTargetPartition);
        }

        void BindTypedEntry(KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances> entry)
        {
            var isSubgroupMerge = AttendanceLabMerges.TryDestination(
                schedule,
                labMerges,
                entry.Key,
                out var mergedPartition);
            var targetPartition = isSubgroupMerge ? mergedPartition : entry.Key.GroupPartition;
            var slots = ResolveEffectiveSlots(
                schedule,
                timeline,
                entry.Key,
                defaultPartition: targetPartition,
                labPartition: targetPartition);
            var boundBySlot = BindColumnsToSlots(
                schedule,
                entry.Key,
                entry.Value,
                slots,
                diagnostics,
                isMergedLabSubgroupSheet: isSubgroupMerge);
            var normalizedType = SharedLessonSession.NormalizeRegistryType(entry.Key.LessonType);
            var bound = entry.Value with
            {
                BoundColumnsByOccurrence = ProjectBoundColumnsForType(boundBySlot, normalizedType),
            };
            boundMap[entry.Key] = bound;

            if (isSubgroupMerge)
            {
                AddMergedSubgroupSource(entry.Key, mergedPartition, bound);
            }
        }

        void BindSplitDatedSheetGroup(
            List<KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances>> splitGroup)
        {
            // Check date-wide untimed column overflow across all slices from the same worksheet.
            var representativeKey = splitGroup[0].Key with
            {
                LessonType = LessonType.None,
            };
            var combinedSlots = ResolveMixedOrSplitSlots(
                representativeKey,
                out bool isLabSubgroupMerge,
                out _);

            // Untimed columns bind by their position relative to timed anchors,
            // so the slices are recombined in their original worksheet order.
            var splitColumns = new List<SplitSheetColumn>();
            for (int sliceIndex = 0; sliceIndex < splitGroup.Count; sliceIndex++)
            {
                var slice = splitGroup[sliceIndex];
                var sliceDates = slice.Value.Dates!.Value;
                var sourceColumnIndexes = slice.Value.SourceColumnIndexes;
                for (int col = 0; col < sliceDates.Length; col++)
                {
                    int worksheetColumnIndex = sourceColumnIndexes?[col] ?? splitColumns.Count;
                    var owner = new SplitColumnOwner(SliceIndex: sliceIndex, SliceColumnIndex: col);
                    splitColumns.Add(new SplitSheetColumn(
                        WorksheetColumnIndex: worksheetColumnIndex,
                        Date: sliceDates[col],
                        LessonType: slice.Key.LessonType,
                        Owner: owner));
                }
            }

            splitColumns.Sort((left, right) => left.WorksheetColumnIndex.CompareTo(right.WorksheetColumnIndex));
            var combinedDates = splitColumns
                .Select(column => column.Date)
                .ToImmutableArray();
            var combinedTypes = splitColumns
                .Select(column => column.LessonType)
                .ToImmutableArray();

            var syntheticSheet = splitGroup[0].Value with
            {
                Dates = combinedDates,
                ColumnLessonTypes = combinedTypes,
            };
            var boundCombined = BindColumnsToSlots(
                schedule,
                representativeKey,
                syntheticSheet,
                combinedSlots,
                diagnostics,
                isMergedLabSubgroupSheet: isLabSubgroupMerge);

            var perSliceBound = new ImmutableDictionary<DateTime, int>.Builder[splitGroup.Count];
            for (int sliceIndex = 0; sliceIndex < splitGroup.Count; sliceIndex++)
            {
                perSliceBound[sliceIndex] = ImmutableDictionary.CreateBuilder<DateTime, int>();
            }

            foreach (var pair in boundCombined)
            {
                var owner = splitColumns[pair.Value].Owner;
                perSliceBound[owner.SliceIndex][pair.Key.DateTime] = owner.SliceColumnIndex;
            }

            for (int sliceIndex = 0; sliceIndex < splitGroup.Count; sliceIndex++)
            {
                var slice = splitGroup[sliceIndex];
                var bound = slice.Value with
                {
                    BoundColumnsByOccurrence = perSliceBound[sliceIndex].ToImmutable(),
                };
                boundMap[slice.Key] = bound;

                if (AttendanceLabMerges.TryDestination(
                        schedule,
                        labMerges,
                        slice.Key,
                        out var sliceMergedPartition))
                {
                    AddMergedSubgroupSource(slice.Key, sliceMergedPartition, bound);
                }
            }
        }
    }

    private static ImmutableDictionary<DateTime, int> ProjectBoundColumnsForType(
        ImmutableDictionary<EffectiveSlotKey, int> boundBySlot,
        LessonType normalizedType)
    {
        var projected = ImmutableDictionary.CreateBuilder<DateTime, int>();
        foreach (var pair in boundBySlot)
        {
            if (pair.Key.RegistryType == normalizedType)
            {
                projected[pair.Key.DateTime] = pair.Value;
            }
        }

        return projected.ToImmutable();
    }

    private static EffectiveSlot[] FilterOutTypesCoveredByDedicatedSheets(
        Schedule schedule,
        StudentsLookupKey mixedKey,
        StudentAttendanceList.BetterAttendances sheet,
        EffectiveSlot[] slots,
        HashSet<StudentsLookupKey> dedicatedKeys,
        GroupPartitionKey labTargetPartition,
        bool isMergedLabSubgroupSheet)
    {
        if (slots.Length == 0 || mixedKey.Groups.IsEmpty)
        {
            return slots;
        }

        var explicitTypes = new HashSet<LessonType>();
        if (sheet.ColumnLessonTypes is { } columnTypes)
        {
            foreach (var colType in columnTypes)
            {
                if (colType != LessonType.None)
                {
                    explicitTypes.Add(SharedLessonSession.NormalizeRegistryType(colType));
                }
            }
        }

        var candidateExcluded = new HashSet<LessonType>();
        foreach (var slot in slots)
        {
            if (explicitTypes.Contains(slot.RegistryType))
            {
                continue;
            }

            var effectivePartition = slot.RegistryType == LessonType.Lab
                ? labTargetPartition
                : mixedKey.GroupPartition;
            if (IsTypeCoveredByDedicatedSheet(
                    mixedKey,
                    slot.RegistryType,
                    effectivePartition,
                    dedicatedKeys))
            {
                candidateExcluded.Add(slot.RegistryType);
            }
        }

        if (candidateExcluded.Count == 0)
        {
            return slots;
        }

        var remaining = slots
            .Where(slot => !candidateExcluded.Contains(slot.RegistryType))
            .ToArray();
        if (remaining.Length == 0)
        {
            return slots;
        }

        // Only exclude dedicated-covered types when the sheet's columns actually fit the remaining slots;
        // otherwise the mixed sheet also tracks that type (e.g., untyped Curs+Lab columns on the same day).
        if (ExclusionUnbindsSheetColumns(
                schedule,
                mixedKey,
                sheet,
                allSlots: slots,
                remainingSlots: remaining,
                isMergedLabSubgroupSheet: isMergedLabSubgroupSheet))
        {
            return slots;
        }

        return remaining;
    }

    /// <summary>
    /// Dry-runs the real binder against both slot sets, so the exclusion decision follows
    /// the same timed-slot reservation and untimed feasibility rules as the final bind.
    /// Exclusion is unsafe when a column that binds against all slots no longer binds without
    /// the excluded slots. Columns that fail to bind either way do not block exclusion.
    /// </summary>
    private static bool ExclusionUnbindsSheetColumns(
        Schedule schedule,
        StudentsLookupKey mixedKey,
        StudentAttendanceList.BetterAttendances sheet,
        EffectiveSlot[] allSlots,
        EffectiveSlot[] remainingSlots,
        bool isMergedLabSubgroupSheet)
    {
        if (sheet.Dates is null)
        {
            return false;
        }

        var boundWithAllSlots = BindColumnsToSlots(
            schedule,
            mixedKey,
            sheet,
            allSlots,
            diagnostics: null,
            isMergedLabSubgroupSheet: isMergedLabSubgroupSheet);
        var boundWithRemainingSlots = BindColumnsToSlots(
            schedule,
            mixedKey,
            sheet,
            remainingSlots,
            diagnostics: null,
            isMergedLabSubgroupSheet: isMergedLabSubgroupSheet);
        var remainingBoundColumns = boundWithRemainingSlots.Values.ToHashSet();
        foreach (int column in boundWithAllSlots.Values)
        {
            if (!remainingBoundColumns.Contains(column))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTypeCoveredByDedicatedSheet(
        StudentsLookupKey mixedKey,
        LessonType normalizedType,
        GroupPartitionKey effectivePartition,
        HashSet<StudentsLookupKey> dedicatedKeys)
    {
        foreach (var existingKey in dedicatedKeys)
        {
            if (existingKey.CourseId != mixedKey.CourseId)
            {
                continue;
            }

            if (existingKey.GroupPartition != mixedKey.GroupPartition
                && existingKey.GroupPartition != effectivePartition)
            {
                continue;
            }

            if (existingKey.LessonType == LessonType.None)
            {
                continue;
            }

            if (SharedLessonSession.NormalizeRegistryType(existingKey.LessonType) != normalizedType)
            {
                continue;
            }

            if (mixedKey.Groups.All(existingKey.Groups.Contains))
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct ExactGroupSlotKey(DateOnly Date, LessonType RegistryType);

    private static EffectiveSlot[] ResolveEffectiveSlots(
        Schedule schedule,
        EffectiveLessonTimeline timeline,
        StudentsLookupKey key,
        GroupPartitionKey defaultPartition,
        GroupPartitionKey labPartition)
    {
        var requestedNormalizedType = key.LessonType == LessonType.None
            ? LessonType.None
            : SharedLessonSession.NormalizeRegistryType(key.LessonType);
        var orderedKeyGroups = key.Groups.Ordered();
        var exactMultiGroupSlotKeys = new HashSet<ExactGroupSlotKey>();

        if (!orderedKeyGroups.IsEmpty && !orderedKeyGroups.IsSingleGroup)
        {
            foreach (var occ in timeline.AllOccurrences)
            {
                var lesson = schedule.Get(occ.LessonId).Lesson;
                if (!MatchesCourseTypeAndPartition(lesson, occ.LessonId))
                {
                    continue;
                }

                if (lesson.Groups.Ordered().IsSetEquals(orderedKeyGroups))
                {
                    var exactDate = DateOnly.FromDateTime(occ.DateTime);
                    var exactType = SharedLessonSession.NormalizeRegistryType(lesson.Type);
                    exactMultiGroupSlotKeys.Add(new ExactGroupSlotKey(exactDate, exactType));
                }
            }
        }

        var seen = new HashSet<EffectiveSlotKey>();
        var slots = new List<EffectiveSlot>();

        foreach (var occ in timeline.AllOccurrences)
        {
            var lesson = schedule.Get(occ.LessonId).Lesson;
            if (!MatchesCourseTypeAndPartition(lesson, occ.LessonId))
            {
                continue;
            }

            var normalizedType = SharedLessonSession.NormalizeRegistryType(lesson.Type);
            if (orderedKeyGroups.IsSingleGroup)
            {
                if (!lesson.Groups.Contains(orderedKeyGroups[0]))
                {
                    continue;
                }
            }
            else if (!orderedKeyGroups.IsEmpty)
            {
                if (lesson.Groups.IsEmpty)
                {
                    continue;
                }

                var slotDate = DateOnly.FromDateTime(occ.DateTime);
                var exactSlotKey = new ExactGroupSlotKey(slotDate, normalizedType);
                if (exactMultiGroupSlotKeys.Contains(exactSlotKey))
                {
                    if (!lesson.Groups.Ordered().IsSetEquals(orderedKeyGroups))
                    {
                        continue;
                    }
                }
                else if (!lesson.Groups.IsSubSetOf(orderedKeyGroups))
                {
                    continue;
                }
            }

            if (seen.Add(new EffectiveSlotKey(occ.DateTime, normalizedType)))
            {
                slots.Add(new EffectiveSlot(
                    DateTime: occ.DateTime,
                    RegistryType: normalizedType,
                    OriginalType: lesson.Type));
            }
        }

        slots.Sort((left, right) =>
        {
            int dateCompare = left.DateTime.CompareTo(right.DateTime);
            if (dateCompare != 0)
            {
                return dateCompare;
            }

            return left.RegistryType.CompareTo(right.RegistryType);
        });
        return slots.ToArray();

        bool MatchesCourseTypeAndPartition(LessonData lesson, AnyLessonId lessonId)
        {
            if (lesson.Course != key.CourseId)
            {
                return false;
            }

            var normalizedType = SharedLessonSession.NormalizeRegistryType(lesson.Type);
            if (requestedNormalizedType != LessonType.None && normalizedType != requestedNormalizedType)
            {
                return false;
            }

            var expectedPartition = normalizedType == LessonType.Lab
                ? labPartition
                : defaultPartition;
            if (timeline.ProjectedPartition(lessonId) != expectedPartition)
            {
                return false;
            }

            return true;
        }
    }

    private static ImmutableDictionary<EffectiveSlotKey, int> BindColumnsToSlots(
        Schedule schedule,
        StudentsLookupKey key,
        StudentAttendanceList.BetterAttendances sheet,
        EffectiveSlot[] slots,
        RegistrySyncDiagnostics? diagnostics,
        bool isMergedLabSubgroupSheet)
    {
        var dates = sheet.Dates!.Value;
        var columnTypes = sheet.ColumnLessonTypes;
        var defaultType = key.LessonType == LessonType.None
            ? LessonType.None
            : SharedLessonSession.NormalizeRegistryType(key.LessonType);

        var slotsByDate = new Dictionary<DateOnly, List<EffectiveSlot>>();
        foreach (var slot in slots)
        {
            var day = DateOnly.FromDateTime(slot.DateTime);
            if (!slotsByDate.TryGetValue(day, out var daySlots))
            {
                daySlots = [];
                slotsByDate[day] = daySlots;
            }

            daySlots.Add(slot);
        }

        var columnsByDate = new Dictionary<DateOnly, List<SheetColumn>>();
        var unmatchedColumns = new List<SheetColumn>();
        var dateUnmatchedColumns = new List<SheetColumn>();
        var allResolvedDates = new List<DateOnly>();

        for (int colIndex = 0; colIndex < dates.Length; colIndex++)
        {
            var colDate = dates[colIndex];
            var rawColType = columnTypes is { } types && colIndex < types.Length
                ? types[colIndex]
                : defaultType;
            var colType = rawColType == LessonType.None
                ? LessonType.None
                : SharedLessonSession.NormalizeRegistryType(rawColType);
            var column = new SheetColumn(colIndex, colDate, colType);

            var matchingDays = FindMatchingSlotDates(slotsByDate.Keys, colDate);
            if (matchingDays.Count != 1)
            {
                unmatchedColumns.Add(column);
                dateUnmatchedColumns.Add(column);
                if (TryInferCalendarDate(colDate, slots, out var inferred))
                {
                    allResolvedDates.Add(inferred);
                }
                continue;
            }

            var matchedDay = matchingDays[0];
            allResolvedDates.Add(matchedDay);
            if (!columnsByDate.TryGetValue(matchedDay, out var dayColumns))
            {
                dayColumns = [];
                columnsByDate[matchedDay] = dayColumns;
            }

            dayColumns.Add(column);
        }

        var boundBySlot = ImmutableDictionary.CreateBuilder<EffectiveSlotKey, int>();
        var boundSlots = new HashSet<EffectiveSlotKey>();

        foreach (var pair in columnsByDate.OrderBy(entry => entry.Key))
        {
            var daySlots = slotsByDate[pair.Key];
            var dayColumns = pair.Value;
            BindSingleDate(
                daySlots,
                dayColumns: dayColumns,
                boundBySlot,
                boundSlots,
                unmatchedColumns: unmatchedColumns);
        }

        if (isMergedLabSubgroupSheet)
        {
            var shifted = BindToClosestMergedLabSlots(
                slots,
                dateUnmatchedColumns,
                boundBySlot,
                boundSlots);
            var courseName = schedule.Get(key.CourseId).FullName;
            var groupName = key.Groups.ToString(schedule);
            foreach (var shift in shifted)
            {
                unmatchedColumns.Remove(shift.Column);
                diagnostics?.ReportShiftedMergedLabAttendanceDate(
                    course: courseName,
                    @group: groupName,
                    sheetName: sheet.SheetName,
                    attendanceDate: shift.Column.Date,
                    boundLessonDateTime: shift.Slot.DateTime);
            }
        }

        if (unmatchedColumns.Count > 0 && diagnostics is not null)
        {
            ReportUnmatchedColumns(
                schedule,
                key,
                sheet.SheetName,
                slots,
                boundSlots,
                allResolvedDates,
                unmatchedColumns,
                diagnostics);
        }

        return boundBySlot.ToImmutable();
    }

    private readonly record struct ShiftedColumn(SheetColumn Column, EffectiveSlot Slot);

    private readonly record struct DatedColumn(SheetColumn Column, DateOnly Date);

    /// <summary>
    /// A merged lab subgroup sheet keeps the dates of the subgroup's own pre-merge labs, which no
    /// longer exist in the merged schedule. Each such Lab column binds to the closest unbound merged
    /// lab, preserving column order between the columns already bound by exact date.
    /// </summary>
    private static List<ShiftedColumn> BindToClosestMergedLabSlots(
        EffectiveSlot[] slots,
        List<SheetColumn> dateUnmatchedColumns,
        ImmutableDictionary<EffectiveSlotKey, int>.Builder boundBySlot,
        HashSet<EffectiveSlotKey> boundSlots)
    {
        var shifted = new List<ShiftedColumn>();
        var candidateColumns = new List<DatedColumn>();
        foreach (var column in dateUnmatchedColumns)
        {
            if (column.TypeConstraint != LessonType.Lab)
            {
                continue;
            }

            if (!TryInferCalendarDate(column.Date, slots, out var date))
            {
                continue;
            }

            candidateColumns.Add(new DatedColumn(column, date));
        }

        if (candidateColumns.Count == 0)
        {
            return shifted;
        }

        candidateColumns.Sort((left, right) => left.Column.ColumnIndex.CompareTo(right.Column.ColumnIndex));
        var anchorDateByColumn = boundBySlot.ToDictionary(
            keySelector: pair => pair.Value,
            elementSelector: pair => pair.Key.DateTime);

        int runStart = 0;
        while (runStart < candidateColumns.Count)
        {
            var (lowerBound, upperBound) = FindAnchorBounds(candidateColumns[runStart].Column.ColumnIndex);
            int runEnd = runStart + 1;
            while (runEnd < candidateColumns.Count
                && FindAnchorBounds(candidateColumns[runEnd].Column.ColumnIndex) == (lowerBound, upperBound))
            {
                runEnd++;
            }

            var run = candidateColumns.GetRange(index: runStart, count: runEnd - runStart);
            var freeSlots = slots
                .Where(slot => slot.RegistryType == LessonType.Lab)
                .Where(slot => !boundSlots.Contains(new EffectiveSlotKey(slot.DateTime, slot.RegistryType)))
                .Where(slot => lowerBound is not { } lower || slot.DateTime > lower)
                .Where(slot => upperBound is not { } upper || slot.DateTime < upper)
                .ToArray();
            var assignment = AssignClosestInOrder(run, freeSlots);
            if (assignment is not null)
            {
                for (int i = 0; i < run.Count; i++)
                {
                    var slot = freeSlots[assignment[i]];
                    var slotKey = new EffectiveSlotKey(slot.DateTime, slot.RegistryType);
                    boundBySlot[slotKey] = run[i].Column.ColumnIndex;
                    boundSlots.Add(slotKey);
                    shifted.Add(new ShiftedColumn(run[i].Column, slot));
                }
            }

            runStart = runEnd;
        }

        return shifted;

        (DateTime? Lower, DateTime? Upper) FindAnchorBounds(int columnIndex)
        {
            DateTime? lower = null;
            int lowerColumn = int.MinValue;
            DateTime? upper = null;
            int upperColumn = int.MaxValue;
            foreach (var anchor in anchorDateByColumn)
            {
                if (anchor.Key < columnIndex && anchor.Key > lowerColumn)
                {
                    lowerColumn = anchor.Key;
                    lower = anchor.Value;
                }
                else if (anchor.Key > columnIndex && anchor.Key < upperColumn)
                {
                    upperColumn = anchor.Key;
                    upper = anchor.Value;
                }
            }

            return (lower, upper);
        }
    }

    /// <summary>
    /// Order-preserving assignment of columns to slots with the least total day distance;
    /// ties prefer earlier slots. Returns null when there are fewer slots than columns.
    /// </summary>
    private static int[]? AssignClosestInOrder(List<DatedColumn> columns, EffectiveSlot[] slots)
    {
        int columnCount = columns.Count;
        int slotCount = slots.Length;
        if (columnCount > slotCount)
        {
            return null;
        }

        // cost[i, j]: least distance placing the first i columns within the first j slots.
        var cost = new long[columnCount + 1, slotCount + 1];
        for (int i = 1; i <= columnCount; i++)
        {
            for (int j = 0; j <= slotCount; j++)
            {
                if (j < i)
                {
                    cost[i, j] = long.MaxValue;
                    continue;
                }

                long take = cost[i - 1, j - 1] + Distance(columnIndex: i - 1, slotIndex: j - 1);
                long skip = j > i ? cost[i, j - 1] : long.MaxValue;
                cost[i, j] = Math.Min(take, skip);
            }
        }

        var assignment = new int[columnCount];
        int slotIndex = slotCount;
        for (int i = columnCount; i >= 1; i--)
        {
            while (slotIndex > i && cost[i, slotIndex - 1] <= cost[i, slotIndex])
            {
                slotIndex--;
            }

            assignment[i - 1] = slotIndex - 1;
            slotIndex--;
        }

        return assignment;

        long Distance(int columnIndex, int slotIndex)
        {
            var slotDate = DateOnly.FromDateTime(slots[slotIndex].DateTime);
            return Math.Abs(slotDate.DayNumber - columns[columnIndex].Date.DayNumber);
        }
    }

    private static List<DateOnly> FindMatchingSlotDates(
        IEnumerable<DateOnly> slotDates,
        AttendanceDate attendanceDate)
    {
        var matches = new List<DateOnly>();
        foreach (var day in slotDates)
        {
            if (day.Month != attendanceDate.Month || day.Day != attendanceDate.Day)
            {
                continue;
            }

            if (attendanceDate.Year is { } year && day.Year != year)
            {
                continue;
            }

            matches.Add(day);
        }

        return matches;
    }

    private static void BindSingleDate(
        List<EffectiveSlot> daySlots,
        List<SheetColumn> dayColumns,
        ImmutableDictionary<EffectiveSlotKey, int>.Builder boundBySlot,
        HashSet<EffectiveSlotKey> boundSlots,
        List<SheetColumn> unmatchedColumns)
    {
        var pinnedSlotByColumnPos = new Dictionary<int, int>();
        var pinnedColumnPosBySlot = new Dictionary<int, List<int>>();
        var untimedColumnPositions = new List<int>();

        // Pass 1: pin columns with explicit Time (Time + LessonType, then Time-only).
        for (int pos = 0; pos < dayColumns.Count; pos++)
        {
            var col = dayColumns[pos];
            if (col.Date.Time is not { } time)
            {
                untimedColumnPositions.Add(pos);
                continue;
            }

            var matchingSlotIndices = new List<int>();
            for (int slotIndex = 0; slotIndex < daySlots.Count; slotIndex++)
            {
                var slot = daySlots[slotIndex];
                if (TimeOnly.FromDateTime(slot.DateTime) != time)
                {
                    continue;
                }

                if (col.TypeConstraint != LessonType.None && slot.RegistryType != col.TypeConstraint)
                {
                    continue;
                }

                matchingSlotIndices.Add(slotIndex);
            }

            if (matchingSlotIndices.Count != 1)
            {
                unmatchedColumns.Add(col);
                continue;
            }

            int matchedSlot = matchingSlotIndices[0];
            if (!pinnedColumnPosBySlot.TryGetValue(matchedSlot, out var claimants))
            {
                claimants = [];
                pinnedColumnPosBySlot[matchedSlot] = claimants;
            }

            claimants.Add(pos);
        }

        var usedSlots = new HashSet<int>();
        foreach (var claim in pinnedColumnPosBySlot)
        {
            if (claim.Value.Count > 1)
            {
                // Duplicate timed columns targeting the same slot: leave all unbound and
                // reserve the disputed slot so Pass 2 untimed columns cannot steal it.
                usedSlots.Add(claim.Key);
                foreach (int duplicatePos in claim.Value)
                {
                    unmatchedColumns.Add(dayColumns[duplicatePos]);
                }

                continue;
            }

            int claimedPos = claim.Value[0];
            pinnedSlotByColumnPos[claimedPos] = claim.Key;
            usedSlots.Add(claim.Key);
            var slot = daySlots[claim.Key];
            var slotKey = new EffectiveSlotKey(slot.DateTime, slot.RegistryType);
            boundBySlot[slotKey] = dayColumns[claimedPos].ColumnIndex;
            boundSlots.Add(slotKey);
        }

        if (untimedColumnPositions.Count == 0)
        {
            return;
        }

        var freeSlotIndices = new List<int>();
        for (int slotIndex = 0; slotIndex < daySlots.Count; slotIndex++)
        {
            if (!usedSlots.Contains(slotIndex))
            {
                freeSlotIndices.Add(slotIndex);
            }
        }

        var ctx = new SingleDateBindingContext(
            DaySlots: daySlots,
            DayColumns: dayColumns,
            UntimedColumnPositions: untimedColumnPositions,
            FreeSlotIndices: freeSlotIndices,
            PinnedSlotByColumnPos: pinnedSlotByColumnPos);

        // Safety rule: if untimed columns exceed remaining free occurrences on this date
        // (overall or for any explicit LessonType), leave all untimed columns on this date unbound.
        if (HasExcessUntimedColumns(in ctx))
        {
            foreach (int pos in untimedColumnPositions)
            {
                unmatchedColumns.Add(dayColumns[pos]);
            }

            return;
        }

        // Pass 2: monotone order-preserving assignment for untimed columns.
        // Prefer anchor-consistent ordering; fall back to monotone over free slots if anchors were out of order.
        var assignment = new int[untimedColumnPositions.Count];
        bool matched = TryAssignUntimedMonotone(
            in ctx,
            enforceAnchorBounds: true,
            untimedIndex: 0,
            minFreePos: 0,
            assignment);
        if (!matched && pinnedSlotByColumnPos.Count > 0)
        {
            matched = TryAssignUntimedMonotone(
                in ctx,
                enforceAnchorBounds: false,
                untimedIndex: 0,
                minFreePos: 0,
                assignment);
        }

        if (!matched
            && untimedColumnPositions.All(pos => dayColumns[pos].TypeConstraint != LessonType.None))
        {
            matched = TryAssignFullyTypedByLessonType(in ctx, assignment);
        }

        if (!matched)
        {
            foreach (int pos in untimedColumnPositions)
            {
                unmatchedColumns.Add(dayColumns[pos]);
            }

            return;
        }

        for (int i = 0; i < untimedColumnPositions.Count; i++)
        {
            var col = dayColumns[untimedColumnPositions[i]];
            var slot = daySlots[assignment[i]];
            var slotKey = new EffectiveSlotKey(slot.DateTime, slot.RegistryType);
            boundBySlot[slotKey] = col.ColumnIndex;
            boundSlots.Add(slotKey);
        }
    }

    private static bool HasExcessUntimedColumns(in SingleDateBindingContext ctx)
    {
        if (ctx.UntimedColumnPositions.Count > ctx.FreeSlotIndices.Count)
        {
            return true;
        }

        var untimedByType = new Dictionary<LessonType, int>();
        foreach (int pos in ctx.UntimedColumnPositions)
        {
            var type = ctx.DayColumns[pos].TypeConstraint;
            if (type == LessonType.None)
            {
                continue;
            }

            untimedByType[type] = untimedByType.GetValueOrDefault(type) + 1;
        }

        foreach (var pair in untimedByType)
        {
            int available = 0;
            foreach (int slotIndex in ctx.FreeSlotIndices)
            {
                if (ctx.DaySlots[slotIndex].RegistryType == pair.Key)
                {
                    available += 1;
                }
            }

            if (pair.Value > available)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAssignUntimedMonotone(
        in SingleDateBindingContext ctx,
        bool enforceAnchorBounds,
        int untimedIndex,
        int minFreePos,
        int[] assignment)
    {
        if (untimedIndex == ctx.UntimedColumnPositions.Count)
        {
            return true;
        }

        int colPos = ctx.UntimedColumnPositions[untimedIndex];
        var col = ctx.DayColumns[colPos];
        int minSlotIndex = -1;
        int maxSlotIndex = ctx.DaySlots.Count;

        if (enforceAnchorBounds && ctx.PinnedSlotByColumnPos.Count > 0)
        {
            foreach (var anchor in ctx.PinnedSlotByColumnPos)
            {
                if (anchor.Key < colPos && anchor.Value > minSlotIndex)
                {
                    minSlotIndex = anchor.Value;
                }
                else if (anchor.Key > colPos && anchor.Value < maxSlotIndex)
                {
                    maxSlotIndex = anchor.Value;
                }
            }
        }

        int remainingCols = ctx.UntimedColumnPositions.Count - untimedIndex;
        int lastStart = ctx.FreeSlotIndices.Count - remainingCols;
        for (int freePos = minFreePos; freePos <= lastStart; freePos++)
        {
            int slotIndex = ctx.FreeSlotIndices[freePos];
            if (slotIndex <= minSlotIndex || slotIndex >= maxSlotIndex)
            {
                continue;
            }

            var slot = ctx.DaySlots[slotIndex];
            if (col.TypeConstraint != LessonType.None && slot.RegistryType != col.TypeConstraint)
            {
                continue;
            }

            assignment[untimedIndex] = slotIndex;
            if (TryAssignUntimedMonotone(
                    in ctx,
                    enforceAnchorBounds,
                    untimedIndex: untimedIndex + 1,
                    minFreePos: freePos + 1,
                    assignment))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAssignFullyTypedByLessonType(
        in SingleDateBindingContext ctx,
        int[] assignment)
    {
        var nextSlotPosByType = new Dictionary<LessonType, int>();
        var freeSlotsByType = new Dictionary<LessonType, List<int>>();
        foreach (int slotIndex in ctx.FreeSlotIndices)
        {
            var slotType = ctx.DaySlots[slotIndex].RegistryType;
            if (!freeSlotsByType.TryGetValue(slotType, out var list))
            {
                list = [];
                freeSlotsByType[slotType] = list;
            }

            list.Add(slotIndex);
        }

        for (int i = 0; i < ctx.UntimedColumnPositions.Count; i++)
        {
            var colType = ctx.DayColumns[ctx.UntimedColumnPositions[i]].TypeConstraint;
            if (!freeSlotsByType.TryGetValue(colType, out var slotsForType))
            {
                return false;
            }

            int pos = nextSlotPosByType.GetValueOrDefault(colType);
            if (pos >= slotsForType.Count)
            {
                return false;
            }

            assignment[i] = slotsForType[pos];
            nextSlotPosByType[colType] = pos + 1;
        }

        return true;
    }

    private static void ReportUnmatchedColumns(
        Schedule schedule,
        StudentsLookupKey key,
        string? sheetName,
        EffectiveSlot[] slots,
        HashSet<EffectiveSlotKey> boundSlots,
        List<DateOnly> allResolvedDates,
        List<SheetColumn> unmatchedColumns,
        RegistrySyncDiagnostics diagnostics)
    {
        var courseName = schedule.Get(key.CourseId).FullName;
        var groupName = key.Groups.ToString(schedule);
        DateOnly? latestColumnDate = allResolvedDates.Count > 0 ? allResolvedDates.Max() : null;

        foreach (var col in unmatchedColumns.OrderBy(item => item.ColumnIndex))
        {
            var suggestions = BuildSuggestions(
                col,
                slots,
                boundSlots,
                latestColumnDate);
            diagnostics.ReportUnmatchedAttendanceDate(
                course: courseName,
                @group: groupName,
                sheetName: sheetName,
                attendanceDate: col.Date,
                suggestions: suggestions);
        }
    }

    private static AttendanceDateSuggestion[] BuildSuggestions(
        SheetColumn column,
        EffectiveSlot[] slots,
        HashSet<EffectiveSlotKey> boundSlots,
        DateOnly? latestColumnDate)
    {
        if (slots.Length == 0)
        {
            return [];
        }

        if (!TryInferCalendarDate(column.Date, slots, out var unmatchedDate))
        {
            return [];
        }

        var horizonBase = latestColumnDate is { } latest && latest > unmatchedDate
            ? latest
            : unmatchedDate;
        var cutoffDate = horizonBase.AddDays(14);

        var candidates = new List<AttendanceDateSuggestion>();
        foreach (var slot in slots)
        {
            if (boundSlots.Contains(new EffectiveSlotKey(slot.DateTime, slot.RegistryType)))
            {
                continue;
            }

            if (column.TypeConstraint != LessonType.None && slot.RegistryType != column.TypeConstraint)
            {
                continue;
            }

            var slotDate = DateOnly.FromDateTime(slot.DateTime);
            if (slotDate > cutoffDate)
            {
                continue;
            }

            int distance = Math.Abs(slotDate.DayNumber - unmatchedDate.DayNumber);
            candidates.Add(new AttendanceDateSuggestion(
                ScheduledDateTime: slot.DateTime,
                LessonType: slot.OriginalType,
                DayDistance: distance));
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        candidates.Sort((left, right) =>
        {
            int distCompare = left.DayDistance.CompareTo(right.DayDistance);
            if (distCompare != 0)
            {
                return distCompare;
            }

            return left.ScheduledDateTime.CompareTo(right.ScheduledDateTime);
        });

        const int maxCount = 5;
        if (candidates.Count <= maxCount)
        {
            return candidates.ToArray();
        }

        int cutoffDistance = candidates[maxCount - 1].DayDistance;
        var result = new List<AttendanceDateSuggestion>();
        foreach (var candidate in candidates)
        {
            if (result.Count >= maxCount && candidate.DayDistance > cutoffDistance)
            {
                break;
            }

            result.Add(candidate);
        }

        return result.ToArray();
    }

    private static bool TryInferCalendarDate(
        AttendanceDate attendanceDate,
        EffectiveSlot[] slots,
        out DateOnly inferred)
    {
        if (attendanceDate.Year is { } explicitYear)
        {
            if (TryCreateDate(
                    year: explicitYear,
                    month: attendanceDate.Month,
                    day: attendanceDate.Day,
                    out inferred))
            {
                return true;
            }

            return false;
        }

        if (slots.Length == 0)
        {
            inferred = default;
            return false;
        }

        var distinctYears = slots
            .Select(slot => slot.DateTime.Year)
            .Distinct()
            .Order()
            .ToArray();
        DateOnly best = default;
        int bestDistance = int.MaxValue;
        bool found = false;
        var firstSlotDate = DateOnly.FromDateTime(slots[0].DateTime);
        var lastSlotDate = DateOnly.FromDateTime(slots[^1].DateTime);

        foreach (int year in distinctYears)
        {
            if (!TryCreateDate(
                    year: year,
                    month: attendanceDate.Month,
                    day: attendanceDate.Day,
                    out var candidate))
            {
                continue;
            }

            int distance;
            if (candidate < firstSlotDate)
            {
                distance = firstSlotDate.DayNumber - candidate.DayNumber;
            }
            else if (candidate > lastSlotDate)
            {
                distance = candidate.DayNumber - lastSlotDate.DayNumber;
            }
            else
            {
                distance = 0;
            }

            if (!found || distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
                found = true;
            }
        }

        inferred = best;
        return found;
    }

    private static bool TryCreateDate(int year, int month, int day, out DateOnly date)
    {
        if (year is < 1 or > 9999)
        {
            date = default;
            return false;
        }

        if (month is < 1 or > 12)
        {
            date = default;
            return false;
        }

        if (day < 1 || day > DateTime.DaysInMonth(year: year, month: month))
        {
            date = default;
            return false;
        }

        date = new DateOnly(year: year, month: month, day: day);
        return true;
    }

    private static StudentAttendanceList.BetterAttendances ComposeBoundSubgroupSheets(
        StudentAttendanceList.BetterAttendances[] sources)
    {
        var names = NamesInDb.Create([
            .. sources.SelectMany(source =>
            {
                var orderedNames = source.StudentNames
                    .OrderBy(student => student.Value)
                    .Select(student => student.Key);
                return orderedNames;
            }),
        ]);

        var allBoundDateTimes = new SortedSet<DateTime>();
        foreach (var source in sources)
        {
            if (source.BoundColumnsByOccurrence is { } bound)
            {
                foreach (var dt in bound.Keys)
                {
                    allBoundDateTimes.Add(dt);
                }
            }
        }

        var days = ImmutableArray.CreateBuilder<DayAttendanceList>(allBoundDateTimes.Count);
        var composedBound = ImmutableDictionary.CreateBuilder<DateTime, int>();
        var composedDates = ImmutableArray.CreateBuilder<AttendanceDate>(allBoundDateTimes.Count);

        int dayIndex = 0;
        foreach (var dt in allBoundDateTimes)
        {
            var marks = ImmutableArray.CreateBuilder<Attendance>(names.Count);
            foreach (var source in sources)
            {
                if (source.BoundColumnsByOccurrence is { } bound
                    && bound.TryGetValue(dt, out int sourceCol)
                    && sourceCol >= 0
                    && sourceCol < source.Attendance.DayCount)
                {
                    marks.AddRange(source.Attendance.Day(sourceCol).AsArray());
                }
                else
                {
                    marks.AddRange(Enumerable.Repeat(Attendance.None, source.StudentNames.Count));
                }
            }

            days.Add(new DayAttendanceList(marks.MoveToImmutable()));
            composedBound[dt] = dayIndex;
            composedDates.Add(new AttendanceDate
            {
                Year = dt.Year,
                Month = dt.Month,
                Day = dt.Day,
                Time = TimeOnly.FromDateTime(dt),
            });
            dayIndex += 1;
        }

        return new StudentAttendanceList.BetterAttendances(
            Attendance: new AttendanceLists(days.MoveToImmutable()),
            StudentNames: names,
            Dates: composedDates.MoveToImmutable(),
            BoundColumnsByOccurrence: composedBound.ToImmutable(),
            IsLabMergeProjection: true);
    }
}
