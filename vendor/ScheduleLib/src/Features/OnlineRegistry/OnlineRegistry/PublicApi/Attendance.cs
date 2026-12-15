using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Anton.Utilities;
using ScheduleLib.Parsing;
using Anton.Utilities.Parsing;

namespace ScheduleLib.OnlineRegistry;

public enum Attendance
{
    None,
    NotApplicable, // na
    NotPresent, // a
    MotivatedAbsent, // am
    Present, // <empty>
    Grade, // left alone if this is found
}

public enum AttendanceDateMode
{
    /// <summary>Dates only bound the attendance columns; lessons map by column order.</summary>
    Ignore,

    /// <summary>Every attendance column must carry a date; lessons bind by date, never by order.</summary>
    ValidateAndBind,
}

/// <summary>Year-less dates (dd.MM) match by month/day.</summary>
public readonly record struct AttendanceDate
{
    public required int Month { get; init; }
    public required int Day { get; init; }
    public int? Year { get; init; }
    public TimeOnly? Time { get; init; }

    public bool Matches(DateTime dateTime)
    {
        if (dateTime.Month != Month)
        {
            return false;
        }
        if (dateTime.Day != Day)
        {
            return false;
        }
        if (Year is not null)
        {
            if (dateTime.Year != Year)
            {
                return false;
            }
        }
        if (Time is null)
        {
            return true;
        }
        if (TimeOnly.FromDateTime(dateTime) == Time)
        {
            return true;
        }
        return false;
    }
}

public static class AttendanceHelper
{
    public static Attendance Parse(ReadOnlySpan<char> value)
    {
        switch (value)
        {
            case "a" or "np":
                return Attendance.NotPresent;
            case "am":
                return Attendance.MotivatedAbsent;
            case "":
                return Attendance.Present;
            case "na":
                return Attendance.NotApplicable;
            default:
                return Attendance.Grade;
        }
    }

    public static string ToStringValue(this Attendance attendance)
    {
        return attendance switch
        {
            Attendance.NotApplicable => "na",
            Attendance.NotPresent => "a",
            Attendance.MotivatedAbsent => "am",
            Attendance.Present => "",
            Attendance.Grade => "grade",
            _ => throw Unreachable(),
        };
    }
}

public readonly record struct StudentIndex(int Index);

public readonly struct StudentAttendanceBuilder(Name name)
{
    internal Name Name { get; } = name;

    internal readonly ImmutableArray<Attendance>.Builder Attendances =
        ImmutableArray.CreateBuilder<Attendance>();

    public void Day(Attendance attendance)
    {
        Attendances.Add(attendance);
    }
}

public readonly struct DayAttendanceList(ImmutableArray<Attendance> values)
{
    public bool IsNull => values == default;
    public ImmutableArray<Attendance> AsArray() => values;
    public Attendance Student(int index) => values[index];
    public int StudentCount => values.Length;
}

public readonly struct AttendanceLists
{
    private readonly ImmutableArray<DayAttendanceList> _values;

    internal AttendanceLists(ImmutableArray<DayAttendanceList> values)
    {
        Debug.Assert(values.None(v => v.IsNull));
        _values = values;
    }

    public DayAttendanceList Day(int index) => _values[index];
    public int DayCount => _values.Length;

    public int StudentCount
    {
        get
        {
            if (_values.Length == 0)
            {
                return 0;
            }
            return Day(0).StudentCount;
        }
    }

    public readonly ImmutableArray<DayAttendanceList> Values => _values;
}

public sealed class StudentAttendanceListBuilder()
{
    private readonly List<StudentAttendanceBuilder> _students = new();
    private readonly HashSet<Name> _allNames = new();
    private List<LessonType>? _lessonTypesPerDay = null;
    private List<AttendanceDate>? _datesPerDay = null;
    private string? _sheetName = null;
    private bool _splitTypedDatedColumns = false;

    private const int NoMaxCount = -1;
    private int _maxCountHint = NoMaxCount;

    public void Clear()
    {
        _lessonTypesPerDay = null;
        _datesPerDay = null;
        _sheetName = null;
        _splitTypedDatedColumns = false;
        _allNames.Clear();
        _students.Clear();
        _maxCountHint = NoMaxCount;
    }

    public void SetSheetName(string sheetName)
    {
        _sheetName = sheetName;
    }

    internal void EnableTypedDatedColumnSplit()
    {
        _splitTypedDatedColumns = true;
    }

    public void AddLessonTypes(ReadOnlySpan<LessonType> lessonTypes)
    {
        _lessonTypesPerDay ??= new();
        _lessonTypesPerDay.AddRange(lessonTypes);
    }

    public void AddAttendanceDates(ReadOnlySpan<AttendanceDate> dates)
    {
        _datesPerDay ??= new();
        _datesPerDay.AddRange(dates.ToArray());
    }

    public StudentAttendanceBuilder Student(Name name)
    {
        if (!_allNames.Add(name))
        {
            var studentText = name.ToString();
            throw new DuplicateAttendanceStudentException(studentText);
        }
        var s = new StudentAttendanceBuilder(name);
        _students.Add(s);
        return s;
    }

    public void HintMaxCount(int count)
    {
        Debug.Assert(count >= 0);
        _maxCountHint = count;
    }

    public readonly record struct Result
    {
        public readonly ImmutableArray<Name> Names;
        public readonly AttendanceLists Attendance;
        public readonly ImmutableArray<LessonType>? LessonTypes;
        public readonly ImmutableArray<AttendanceDate>? Dates;
        public readonly string? SheetName;
        internal readonly bool SplitTypedDatedColumns;

        internal Result(
            ImmutableArray<Name> Names,
            AttendanceLists Attendance,
            ImmutableArray<LessonType>? LessonTypes,
            ImmutableArray<AttendanceDate>? Dates,
            string? SheetName = null,
            bool SplitTypedDatedColumns = false)
        {
            Debug.Assert(Names.Length == Attendance.StudentCount);
            if (LessonTypes is { } lt)
            {
                Debug.Assert(lt.Length == Attendance.DayCount);
            }
            if (Dates is { } dates)
            {
                Debug.Assert(dates.Length == Attendance.DayCount);
            }

            this.Names = Names;
            this.Attendance = Attendance;
            this.LessonTypes = LessonTypes;
            this.Dates = Dates;
            this.SheetName = SheetName;
            this.SplitTypedDatedColumns = SplitTypedDatedColumns;
        }
    }

    public Result Build(
        Attendance? missingDaysFiller)
    {
        var maxDayCount = _students.Select(x => x.Attendances.Count)
            .DefaultIfEmpty(0)
            .Max();
        maxDayCount = Math.Max(maxDayCount, _maxCountHint);
        if (missingDaysFiller is { } f)
        {
            foreach (var student in _students)
            {
                var a = student.Attendances;
                a.Capacity = maxDayCount;

                while (a.Count < maxDayCount)
                {
                    a.Add(f);
                }
            }
        }

        if (_lessonTypesPerDay != null)
        {
            if (maxDayCount > _lessonTypesPerDay.Count)
            {
                throw new ExceededLessonTypesCountException(
                    attendanceDayCount: maxDayCount,
                    lessonTypeCount: _lessonTypesPerDay.Count);
            }
        }

        if (_datesPerDay != null)
        {
            if (maxDayCount > _datesPerDay.Count)
            {
                throw new ExceededAttendanceDatesCountException(
                    attendanceDayCount: maxDayCount,
                    dateCount: _datesPerDay.Count);
            }
        }

        foreach (var student in _students)
        {
            if (student.Name is null)
            {
                throw new MissingAttendanceStudentNameException();
            }
            if (student.Attendances.Count != maxDayCount)
            {
                var studentName = student.Name.ToString();
                throw new StudentAttendanceDayCountMismatchException(
                    studentName,
                    actualDayCount: student.Attendances.Count,
                    expectedDayCount: maxDayCount);
            }
        }

        var names = ImmutableArray.CreateBuilder<Name>();
        {
            int count = _students.Count;
            names.SetExactSize(count);
            for (int i = 0; i < count; i++)
            {
                names[i] = _students[i].Name;
            }
        }

        var attendance = ImmutableArray.CreateBuilder<DayAttendanceList>(maxDayCount);
        attendance.SetExactSize(maxDayCount);

        var dayBuilder = ImmutableArray.CreateBuilder<Attendance>();
        for (int dayIndex = 0; dayIndex < maxDayCount; dayIndex++)
        {
            dayBuilder.SetExactSize(_students.Count);

            for (int studentIndex = 0; studentIndex < _students.Count; studentIndex++)
            {
                var student = _students[studentIndex];
                Attendance a;
                if (dayIndex < student.Attendances.Count)
                {
                    a = student.Attendances[dayIndex];
                }
                else
                {
                    a = missingDaysFiller ?? Attendance.None;
                }
                dayBuilder[studentIndex] = a;
            }
            attendance[dayIndex] = new(dayBuilder.MoveToImmutable());
        }

        ImmutableArray<LessonType>? lessonTypes = _lessonTypesPerDay is { } t
            ? [.. t]
            : null;
        ImmutableArray<AttendanceDate>? dates = _datesPerDay is { } d
            ? [.. d]
            : null;
        {
            var n = names.MoveToImmutable();
            var a = new AttendanceLists(attendance.MoveToImmutable());
            var ret = new Result(
                n,
                a,
                lessonTypes,
                dates,
                _sheetName,
                _splitTypedDatedColumns);
            return ret;
        }
    }
}

public readonly record struct AttendanceListEntry(StudentAttendanceListBuilder Builder, bool Existed);

public readonly struct AllStudentAttendanceListBuilder()
{
    private readonly record struct DeferredTypedSplit(
        StudentsLookupKey Key,
        StudentAttendanceListBuilder.Result Result,
        NamesInDb Names);

    private readonly Dictionary<StudentsLookupKey, StudentAttendanceListBuilder> _values = new();

    public AttendanceListEntry TryList(StudentsLookupKey key)
    {
        ref var x = ref CollectionsMarshal.GetValueRefOrAddDefault(
            _values,
            key,
            out bool exists);
        if (!exists)
        {
            x = new();
        }
        return new(x!, exists);
    }

    public StudentAttendanceListBuilder List(
        StudentsLookupKey key,
        Action<StudentAttendanceListBuilder>? b = null)
    {
        var builder = new StudentAttendanceListBuilder();
        _values.Add(key, builder);
        b?.Invoke(builder);
        return builder;
    }

    public StudentAttendanceList Build(
        Attendance? missingDaysFiller = null)
    {
        var map = new Dictionary<StudentsLookupKey, StudentAttendanceList.BetterAttendances>();
        var deferredSplits = new List<DeferredTypedSplit>();
        int nextSourceSheetId = 1;

        foreach (var (key, builder) in _values)
        {
            var x = builder.Build(missingDaysFiller);
            var namesDb = NamesInDb.Create(x.Names);

            bool IsMixedDatedSheet()
            {
                if (key.LessonType != LessonType.None)
                {
                    return false;
                }

                if (x.Dates is null)
                {
                    return false;
                }

                if (x.SplitTypedDatedColumns)
                {
                    if (x.LessonTypes is { } types && types.Contains(LessonType.None))
                    {
                        return true;
                    }

                    return false;
                }

                return true;
            }

            bool isMixedDatedSheet = IsMixedDatedSheet();

            if (!isMixedDatedSheet)
            {
                var lessonTypeNotInKey = key.LessonType == LessonType.None;
                var lessonTypesSpecified = x.LessonTypes != null;
                if (lessonTypeNotInKey != lessonTypesSpecified)
                {
                    throw new AttendanceKeyLessonTypeMismatchException(key, lessonTypesSpecified);
                }
            }

            if (!isMixedDatedSheet && x.LessonTypes is { })
            {
                deferredSplits.Add(new DeferredTypedSplit(key, x, namesDb));
            }
            else
            {
                var value = new StudentAttendanceList.BetterAttendances(
                    Attendance: x.Attendance,
                    StudentNames: namesDb,
                    Dates: x.Dates,
                    ColumnLessonTypes: x.LessonTypes,
                    SheetName: x.SheetName);
                map.Add(key, value);
            }
        }

        foreach (var split in deferredSplits)
        {
            var key = split.Key;
            var x = split.Result;
            var namesDb = split.Names;
            var lessonTypes = x.LessonTypes!.Value;
            int? sourceSheetId = null;
            if (x.Dates is not null)
            {
                sourceSheetId = nextSourceSheetId;
                nextSourceSheetId += 1;
            }

            // TODO:
            // the only immutable array allocation should happen here,
            // it's also happening in StudentAttendanceListBuilder.Build
            using var buffer = OneForEach
                .Enum<LessonType>()
                .RentArray<ImmutableArray<DayAttendanceList>.Builder?>();
            var perLessonTypeBuilders = buffer.Span;
            perLessonTypeBuilders.Clear();

            for (int day = 0; day < lessonTypes.Length; day++)
            {
                var lessonType = lessonTypes[day];
                ref var perLessonBuilder = ref perLessonTypeBuilders[lessonType];
                if (perLessonBuilder == null)
                {
                    perLessonBuilder = ImmutableArray.CreateBuilder<DayAttendanceList>();
                }

                var attendanceList = x.Attendance.Day(day);
                perLessonBuilder.Add(attendanceList);
            }

            foreach (var lessonType in lessonTypes.Distinct())
            {
                var perLessonBuilder = perLessonTypeBuilders[lessonType];
                Debug.Assert(perLessonBuilder != null);

                var lessonKey = key with
                {
                    LessonType = lessonType,
                };
                if (map.ContainsKey(lessonKey))
                {
                    // A dedicated sheet for this exact audience and type takes precedence.
                    continue;
                }

                var attendance = new AttendanceLists(perLessonBuilder.DrainToImmutable());
                ImmutableArray<AttendanceDate>? filteredDates = null;
                ImmutableArray<int>? sourceColumnIndexes = null;
                if (x.Dates is { } dates)
                {
                    var typeColumnIndexes = Enumerable.Range(start: 0, count: lessonTypes.Length)
                        .Where(index => lessonTypes[index] == lessonType)
                        .ToImmutableArray();
                    filteredDates = typeColumnIndexes
                        .Select(index => dates[index])
                        .ToImmutableArray();
                    sourceColumnIndexes = typeColumnIndexes;
                }

                var value = new StudentAttendanceList.BetterAttendances(
                    Attendance: attendance,
                    StudentNames: namesDb,
                    Dates: filteredDates,
                    SheetName: x.SheetName,
                    SourceSheetId: sourceSheetId,
                    SourceColumnIndexes: sourceColumnIndexes);
                map.Add(lessonKey, value);
            }
        }
        return new(map);
    }
}

internal readonly record struct StudentNameSource(
    StudentsLookupKey Key,
    NamesInDb Names,
    bool HasAttendanceData = true);

public readonly record struct AttendanceDayWithNames(
    StudentsLookupKey? SourceKey,
    NamesInDb StudentNames,
    DayAttendanceList Attendance);

public readonly struct StudentAttendanceList
    : IEnumerable<KeyValuePair<StudentsLookupKey, StudentAttendanceList.BetterAttendances>>
{
    public readonly record struct BetterAttendances(
        AttendanceLists Attendance,
        NamesInDb StudentNames,
        ImmutableArray<AttendanceDate>? Dates = null,
        ImmutableArray<LessonType>? ColumnLessonTypes = null,
        string? SheetName = null,
        ImmutableDictionary<DateTime, int>? BoundColumnsByOccurrence = null,
        bool IsLabMergeProjection = false,
        int? SourceSheetId = null,
        ImmutableArray<int>? SourceColumnIndexes = null);

    /// <param name="IncludedRows">
    /// Name indexes of the rows this source contributes, or <see langword="null"/> for every row.
    /// A shared sheet drops the rows of students owned by a parent's own sheet.
    /// </param>
    private readonly record struct ParentAttendance(
        StudentsLookupKey SourceKey,
        LessonGroups CoveredParents,
        BetterAttendances Attendance,
        HashSet<int>? IncludedRows = null)
    {
        public bool IncludesRow(int nameIndex)
        {
            if (IncludedRows is not { } includedRows)
            {
                return true;
            }

            if (includedRows.Contains(nameIndex))
            {
                return true;
            }

            return false;
        }

        public IEnumerable<Name> OrderedRowNames()
        {
            var parentAttendance = this;
            return Attendance.StudentNames.OrderBy(student => student.Value)
                .Where(student => parentAttendance.IncludesRow(student.Value))
                .Select(student => student.Key);
        }

        public int RowCount => IncludedRows?.Count ?? Attendance.StudentNames.Count;

        public NamesInDb RowNames()
        {
            if (IncludedRows is null)
            {
                return Attendance.StudentNames;
            }

            return NamesInDb.Create([.. OrderedRowNames()]);
        }
    }

    private readonly Dictionary<StudentsLookupKey, BetterAttendances> _map;

    public StudentAttendanceList(Dictionary<StudentsLookupKey, BetterAttendances> map)
    {
        _map = map;
    }

    public NamesInDb StudentNames(StudentsLookupKey key)
    {
        key = key.WithGroups(key.Groups.Ordered());

        if (ShouldPreferSharedSheet(key))
        {
            if (TryGetContainingSharedList(key: key, sharedKey: out _, sharedList: out var preferredShared)
                && IsDatedSheet(preferredShared))
            {
                return preferredShared.StudentNames;
            }
        }

        if (TryGetExactOrNormalized(key: key, matchedKey: out _, list: out var list))
        {
            return list.StudentNames;
        }

        if (TryGetContainingSharedList(key: key, sharedKey: out _, sharedList: out var shared))
        {
            return shared.StudentNames;
        }

        if (key.Groups.IsSingleGroup || key.Groups.IsEmpty)
        {
            return NamesInDb.Empty;
        }

        return ComposeParentNames(ParentLists(key));
    }

    internal IEnumerable<StudentNameSource> StudentNameSources(StudentsLookupKey key)
    {
        key = key.WithGroups(key.Groups.Ordered());

        if (ShouldPreferSharedSheet(key))
        {
            if (TryGetContainingSharedList(key: key, sharedKey: out var preferredKey, sharedList: out var preferredShared)
                && IsDatedSheet(preferredShared))
            {
                yield return new(preferredKey, preferredShared.StudentNames, HasAttendanceData(preferredShared));
                if (TryGetExactOrNormalized(key: key, matchedKey: out var exactAlsoKey, list: out var exactAlsoList))
                {
                    yield return new(exactAlsoKey, exactAlsoList.StudentNames, HasAttendanceData(exactAlsoList));
                }

                yield break;
            }
        }

        if (TryGetExactOrNormalized(key: key, matchedKey: out var exactKey, list: out var list))
        {
            yield return new(exactKey, list.StudentNames, HasAttendanceData(list));
            yield break;
        }

        if (TryGetContainingSharedList(key: key, sharedKey: out var sharedKey, sharedList: out var shared))
        {
            yield return new(sharedKey, shared.StudentNames, HasAttendanceData(shared));
            yield break;
        }

        if (key.Groups.IsSingleGroup || key.Groups.IsEmpty)
        {
            yield break;
        }

        foreach (var parent in ParentLists(key))
        {
            yield return new(parent.SourceKey, parent.RowNames(), HasAttendanceData(parent.Attendance));
        }
    }

    private static bool HasAttendanceData(BetterAttendances list)
    {
        if (list.BoundColumnsByOccurrence is { } boundColumns)
        {
            if (boundColumns.Count > 0)
            {
                return true;
            }

            return false;
        }

        if (list.Attendance.DayCount > 0)
        {
            return true;
        }

        return false;
    }

    private static bool IsDatedSheet(BetterAttendances list)
    {
        if (list.BoundColumnsByOccurrence is not null)
        {
            return true;
        }

        if (list.Dates is not null)
        {
            return true;
        }

        return false;
    }

    private static bool HasDatedCoverageForOccurrence(BetterAttendances list, DateTime dateTime)
    {
        if (list.BoundColumnsByOccurrence is { } boundColumns)
        {
            if (boundColumns.ContainsKey(dateTime))
            {
                return true;
            }

            return false;
        }

        if (list.Dates is { } dates)
        {
            foreach (var date in dates)
            {
                if (date.Matches(dateTime))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static NamesInDb ComposeParentNames(IEnumerable<ParentAttendance> parentLists)
    {
        return NamesInDb.Create([.. parentLists.SelectMany(parentList => parentList.OrderedRowNames())]);
    }

    private static bool ShouldPreferSharedSheet(StudentsLookupKey key)
    {
        var normalized = SharedLessonSession.NormalizeRegistryType(key.LessonType);
        if (normalized == LessonType.Curs)
        {
            return true;
        }

        return false;
    }

    private bool TryGetExactOrNormalized(
        StudentsLookupKey key,
        out StudentsLookupKey matchedKey,
        out BetterAttendances list)
    {
        if (_map.TryGetValue(key, out list))
        {
            matchedKey = key;
            return true;
        }

        var normalizedType = SharedLessonSession.NormalizeRegistryType(key.LessonType);
        if (normalizedType != key.LessonType)
        {
            var normalizedKey = key with
            {
                LessonType = normalizedType,
            };
            if (_map.TryGetValue(normalizedKey, out list))
            {
                matchedKey = normalizedKey;
                return true;
            }
        }
        else if (key.LessonType == LessonType.Curs)
        {
            var prelegereKey = key with
            {
                LessonType = LessonType.Prelegere,
            };
            if (_map.TryGetValue(prelegereKey, out list))
            {
                matchedKey = prelegereKey;
                return true;
            }
        }

        matchedKey = default;
        list = default;
        return false;
    }

    private bool TryGetContainingSharedList(
        StudentsLookupKey key,
        out StudentsLookupKey sharedKey,
        out BetterAttendances sharedList)
    {
        sharedKey = default;
        sharedList = default;
        if (key.Groups.IsEmpty)
        {
            return false;
        }

        var requestedNormalizedType = SharedLessonSession.NormalizeRegistryType(key.LessonType);
        bool found = false;
        foreach (var entry in _map)
        {
            if (entry.Key.CourseId != key.CourseId)
            {
                continue;
            }
            if (entry.Key.GroupPartition != key.GroupPartition)
            {
                continue;
            }
            var entryNormalizedType = SharedLessonSession.NormalizeRegistryType(entry.Key.LessonType);
            if (entryNormalizedType != requestedNormalizedType)
            {
                continue;
            }
            if (entry.Key.Groups.Count <= key.Groups.Count)
            {
                continue;
            }
            if (!key.Groups.IsSubSetOf(entry.Key.Groups))
            {
                continue;
            }
            if (found)
            {
                sharedKey = default;
                sharedList = default;
                return false;
            }

            sharedKey = entry.Key;
            sharedList = entry.Value;
            found = true;
        }

        return found;
    }

    /// <summary>
    /// Resolves one attendance source per requested parent. A parent's own sheet takes precedence;
    /// a shared sheet covers only the parents without one and drops the rows of students
    /// listed on an overlapping parent's own sheet. Two shared sheets covering the same parent
    /// cannot attribute that parent's rows and are reported.
    /// </summary>
    private List<ParentAttendance> ParentLists(StudentsLookupKey key)
    {
        var orderedParents = key.Groups.Ordered();
        var sourceByParent = new Dictionary<GroupId, ParentAttendance>();
        var ownSheetParents = new LessonGroups();
        foreach (var parent in orderedParents)
        {
            var singleParentKey = key.WithGroups(new LessonGroups { parent });
            if (TryGetExactOrNormalized(key: singleParentKey, matchedKey: out var exactKey, list: out var list))
            {
                sourceByParent[parent] = new(exactKey, new LessonGroups { parent }, list);
                ownSheetParents.Add(parent);
            }
        }

        foreach (var parent in orderedParents)
        {
            if (sourceByParent.ContainsKey(parent))
            {
                continue;
            }

            var singleParentKey = key.WithGroups(new LessonGroups { parent });
            if (!TryGetContainingSharedList(key: singleParentKey, sharedKey: out var sharedKey, sharedList: out var shared))
            {
                continue;
            }

            var covered = new LessonGroups();
            var ownSheetNames = new HashSet<Name>(Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer.Instance);
            foreach (var requested in orderedParents)
            {
                if (!sharedKey.Groups.Contains(requested))
                {
                    continue;
                }

                if (ownSheetParents.Contains(requested))
                {
                    ownSheetNames.UnionWith(sourceByParent[requested].Attendance.StudentNames.Select(student => student.Key));
                    continue;
                }

                if (sourceByParent.TryGetValue(requested, out var otherShared))
                {
                    throw new OverlappingParentAttendanceSourcesException(
                        firstSource: otherShared.SourceKey,
                        secondSource: sharedKey);
                }

                covered.Add(requested);
            }

            HashSet<int>? includedRows = null;
            if (ownSheetNames.Count > 0)
            {
                includedRows = shared.StudentNames
                    .Where(student => !ownSheetNames.Contains(student.Key))
                    .Select(student => student.Value)
                    .ToHashSet();
            }

            var source = new ParentAttendance(sharedKey, covered, shared, includedRows);
            foreach (var coveredParent in covered)
            {
                sourceByParent[coveredParent] = source;
            }
        }

        var seenSources = new HashSet<StudentsLookupKey>();
        var sources = new List<ParentAttendance>();
        foreach (var parent in orderedParents)
        {
            if (sourceByParent.TryGetValue(parent, out var source) && seenSources.Add(source.SourceKey))
            {
                sources.Add(source);
            }
        }

        return sources;
    }

    public DayAttendanceList Get(AttendanceLookupKey key)
    {
        var attendanceKey = new StudentsLookupKey(
            courseId: key.CourseId,
            groups: key.Groups.Value.Ordered(),
            groupPartition: key.GroupPartition,
            lessonType: key.LessonType);

        if (TryResolveSingleSheetForOccurrence(
                attendanceKey: attendanceKey,
                key.DateTime,
                matchedKey: out _,
                matchedList: out var list))
        {
            return GetDay(key, list);
        }

        if (attendanceKey.Groups.IsSingleGroup || attendanceKey.Groups.IsEmpty)
        {
            return new([]);
        }

        return ComposeParentAttendance(ParentLists(attendanceKey), key);
    }

    public AttendanceDayWithNames GetWithNames(AttendanceLookupKey key)
    {
        var attendanceKey = new StudentsLookupKey(
            courseId: key.CourseId,
            groups: key.Groups.Value.Ordered(),
            groupPartition: key.GroupPartition,
            lessonType: key.LessonType);

        if (TryResolveSingleSheetForOccurrence(
                attendanceKey: attendanceKey,
                key.DateTime,
                matchedKey: out var matchedKey,
                matchedList: out var list))
        {
            return new AttendanceDayWithNames(
                SourceKey: matchedKey,
                StudentNames: list.StudentNames,
                Attendance: GetDay(key, list));
        }

        if (attendanceKey.Groups.IsSingleGroup || attendanceKey.Groups.IsEmpty)
        {
            return new AttendanceDayWithNames(
                SourceKey: null,
                StudentNames: NamesInDb.Empty,
                Attendance: new([]));
        }

        var parentLists = ParentLists(attendanceKey);
        var composedNames = ComposeParentNames(parentLists);
        var composedAttendance = ComposeParentAttendance(parentLists, key);
        return new AttendanceDayWithNames(
            SourceKey: null,
            StudentNames: composedNames,
            Attendance: composedAttendance);
    }

    private bool TryResolveSingleSheetForOccurrence(
        StudentsLookupKey attendanceKey,
        DateTime dateTime,
        out StudentsLookupKey matchedKey,
        out BetterAttendances matchedList)
    {
        if (ShouldPreferSharedSheet(attendanceKey))
        {
            if (TryGetContainingSharedList(key: attendanceKey, sharedKey: out var preferredKey, sharedList: out var preferredShared)
                && HasDatedCoverageForOccurrence(preferredShared, dateTime))
            {
                matchedKey = preferredKey;
                matchedList = preferredShared;
                return true;
            }
        }

        if (TryGetExactOrNormalized(key: attendanceKey, matchedKey: out var exactKey, list: out var exactList))
        {
            matchedKey = exactKey;
            matchedList = exactList;
            return true;
        }

        if (TryGetContainingSharedList(key: attendanceKey, sharedKey: out var sharedKey, sharedList: out var sharedList))
        {
            matchedKey = sharedKey;
            matchedList = sharedList;
            return true;
        }

        matchedKey = default;
        matchedList = default;
        return false;
    }

    private static DayAttendanceList ComposeParentAttendance(
        IEnumerable<ParentAttendance> parentLists,
        AttendanceLookupKey key)
    {
        var attendance = ImmutableArray.CreateBuilder<Attendance>();
        foreach (var parent in parentLists)
        {
            // Separate sheets require dates: a shared audience's ordinal does not identify a parent's day.
            var active = key.ActiveGroups is not { } activeGroups
                || parent.CoveredParents.Any(activeGroups.Contains);

            var hasDatedAttendance = active && IsDatedSheet(parent.Attendance);
            var day = hasDatedAttendance
                ? GetDay(key, parent.Attendance)
                    .AsArray()
                : [];
            if (day.Length == parent.Attendance.StudentNames.Count)
            {
                for (int row = 0; row < day.Length; row++)
                {
                    if (parent.IncludesRow(row))
                    {
                        attendance.Add(day[row]);
                    }
                }
            }
            else
            {
                attendance.AddRange(Enumerable.Repeat(Attendance.None, parent.RowCount));
            }
        }
        return new(attendance.ToImmutable());
    }

    private static DayAttendanceList GetDay(AttendanceLookupKey key, BetterAttendances list)
    {
        if (list.BoundColumnsByOccurrence is { } boundColumns)
        {
            if (boundColumns.TryGetValue(key.DateTime, out int boundIndex))
            {
                if (boundIndex >= 0 && boundIndex < list.Attendance.DayCount)
                {
                    return list.Attendance.Day(boundIndex);
                }
            }

            return new([]);
        }

        if (list.Dates is { } dates)
        {
            // Date-bound sheet: bind by scheduled occurrence date, never by column order.
            int found = -1;
            for (int i = 0; i < dates.Length; i++)
            {
                if (!dates[i].Matches(key.DateTime))
                {
                    continue;
                }
                if (found >= 0)
                {
                    // Ambiguous: the same date appears twice. Leave unchanged
                    // rather than writing attendance to the wrong occurrence.
                    return new([]);
                }
                found = i;
            }
            if (found < 0 || found >= list.Attendance.DayCount)
            {
                // No attendance column for this scheduled date: leave unchanged.
                return new([]);
            }
            return list.Attendance.Day(found);
        }
        if (key.DayIndex < list.Attendance.DayCount)
        {
            return list.Attendance.Day(key.DayIndex);
        }
        return new([]);
    }

    public IEnumerator<KeyValuePair<StudentsLookupKey, BetterAttendances>> GetEnumerator() => _map.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public readonly record struct OptionalIndex(int Value)
{
    public static OptionalIndex Invalid => new(-1);
    public bool IsInvalid => Value < 0;
}

public readonly struct NamesInDb : IEnumerable<KeyValuePair<Name, int>>
{
    private readonly Dictionary<Name, int> _map;

    public static readonly NamesInDb Empty = Create([]);

    public static NamesInDb Create(ImmutableArray<Name> arr)
    {
        var ret = new Dictionary<Name, int>(Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer.Instance);
        for (int i = 0; i < arr.Length; i++)
        {
            var name = arr[i];
            if (!ret.TryAdd(name, i))
            {
                var nameText = name.ToString();
                throw new DuplicateAttendanceNameException(nameText);
            }
        }
        return new(ret);
    }

    private NamesInDb(Dictionary<Name, int> map)
    {
        _map = map;
    }

    public OptionalIndex NameToIndex(Name name)
    {
        if (_map.TryGetValue(name, out int i))
        {
            return new(i);
        }
        return OptionalIndex.Invalid;
    }

    public int Count
    {
        get
        {
            return _map.Count;
        }
    }

    public IEnumerator<KeyValuePair<Name, int>> GetEnumerator() => _map.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal readonly struct StudentNameRemapHelper
{
    private readonly int Count;
    private readonly OptionalIndex[] DbToHtmlIndexMap;

    internal StudentNameRemapHelper(int count, OptionalIndex[] dbToHtmlIndexMap)
    {
        Count = count;
        DbToHtmlIndexMap = dbToHtmlIndexMap;
    }

    internal static Dictionary<Name, Name> BuildAliases(IReadOnlyDictionary<string, string>? studentNames)
    {
        var aliases = new Dictionary<Name, Name>(Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer.Instance);
        if (studentNames is null)
        {
            return aliases;
        }

        foreach (var alias in studentNames)
        {
            var aliasKey = StudentNameParser.Parse(alias.Key);
            var aliasValue = StudentNameParser.Parse(alias.Value);
            aliases.Add(key: aliasKey, value: aliasValue);
        }

        return aliases;
    }

    internal static StudentNameRemapHelper Create(
        HtmlStudent[] namesInHtml,
        NamesInDb namesInDb,
        List<Name> outNotFoundIndices,
        IReadOnlyDictionary<string, string>? studentNames = null,
        ISet<Name>? matchedNames = null,
        IReadOnlySet<Name>? allowedSourceNames = null,
        bool excludeExpelled = false)
    {
        var aliases = BuildAliases(studentNames);

        var dbToHtmlIndexMap = new OptionalIndex[namesInDb.Count];
        var count = namesInHtml.Length;
        Array.Fill(dbToHtmlIndexMap, OptionalIndex.Invalid);

        for (int i = 0; i < namesInHtml.Length; i++)
        {
            if (excludeExpelled)
            {
                if (namesInHtml[i].IsExpelled)
                {
                    continue;
                }
            }

            var parser = new SequenceReader(namesInHtml[i].Name);
            var name = StudentNameParser.Parse(ref parser);
            var sourceName = aliases.GetValueOrDefault(key: name, defaultValue: name);
            if (allowedSourceNames is not null && !allowedSourceNames.Contains(sourceName))
            {
                continue;
            }

            var remappedIndex = namesInDb.NameToIndex(sourceName);
            if (!remappedIndex.IsInvalid)
            {
                var previous = dbToHtmlIndexMap[remappedIndex.Value];
                if (!previous.IsInvalid)
                {
                    throw new AmbiguousRegistryStudentException(
                        firstStudent: namesInHtml[previous.Value].Name,
                        secondStudent: namesInHtml[i].Name);
                }
                dbToHtmlIndexMap[remappedIndex.Value] = new(i);
                matchedNames?.Add(sourceName);
            }

            if (remappedIndex.IsInvalid
                && !namesInHtml[i].IsExpelled
                // If no students are given, just ignore this completely.
                && namesInDb.Count != 0)
            {
                outNotFoundIndices.Add(sourceName);
            }
        }
        return new(count, dbToHtmlIndexMap);
    }

    internal static void MatchActiveRosterNames(
        HtmlStudent[] roster,
        IReadOnlySet<Name> candidateNames,
        Dictionary<Name, Name> aliases,
        out HashSet<Name> matchedNames,
        out HashSet<Name> ambiguousNames)
    {
        var comparer = Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer.Instance;
        matchedNames = new HashSet<Name>(comparer);
        ambiguousNames = new HashSet<Name>(comparer);
        if (candidateNames.Count == 0 || roster.Length == 0)
        {
            return;
        }

        foreach (var student in roster)
        {
            if (student.IsExpelled)
            {
                continue;
            }

            var parser = new SequenceReader(student.Name);
            var name = StudentNameParser.Parse(ref parser);
            var sourceName = aliases.GetValueOrDefault(key: name, defaultValue: name);
            if (!candidateNames.Contains(sourceName))
            {
                continue;
            }

            if (!matchedNames.Add(sourceName))
            {
                ambiguousNames.Add(sourceName);
            }
        }

        matchedNames.ExceptWith(ambiguousNames);
    }

    public Attendance[] RemapToHtml(ImmutableArray<Attendance> attendanceInDb)
    {
        var result = new Attendance[Count];
        for (int i = 0; i < attendanceInDb.Length; i++)
        {
            var outIndex = DbToHtmlIndexMap[i];
            if (!outIndex.IsInvalid)
            {
                result[outIndex.Value] = attendanceInDb[i];
            }
        }
        return result;
    }
}
