using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AutoConstructor.Attributes;
using Anton.Utilities;
using ScheduleLib.Parsing;

namespace ScheduleLib;

public sealed class Schedule
{
    public readonly ImmutableArray<WeeklyLesson> WeeklyLessons;
    public readonly ImmutableArray<OneTimeLesson> OneTimeLessons;
    public readonly ImmutableArray<Group> Groups;
    public readonly ImmutableArray<Teacher> Teachers;
    public readonly ImmutableArray<Course> Courses;
    public readonly ImmutableArray<Period> Periods;
    public readonly ImmutableArray<DetectedLabSubGroupMerge> AutomaticLabSubGroupMerges;
    public readonly ImmutableArray<LabSubGroupMergeDiagnostic> LabSubGroupMergeDiagnostics;
    public readonly ImmutableHashSet<WeeklyLessonId> SuppressedWeeklyLessons;

    public Schedule(
        ImmutableArray<WeeklyLesson> weeklyLessons,
        ImmutableArray<OneTimeLesson> oneTimeLessons,
        ImmutableArray<Group> groups,
        ImmutableArray<Teacher> teachers,
        ImmutableArray<Course> courses,
        ImmutableArray<Period> periods,
        ImmutableArray<DetectedLabSubGroupMerge>? automaticLabSubGroupMerges = null,
        ImmutableArray<LabSubGroupMergeDiagnostic>? labSubGroupMergeDiagnostics = null,
        ImmutableHashSet<WeeklyLessonId>? suppressedWeeklyLessons = null)
    {
        WeeklyLessons = weeklyLessons;
        OneTimeLessons = oneTimeLessons;
        Groups = groups;
        Teachers = teachers;
        Courses = courses;
        Periods = periods;
        AutomaticLabSubGroupMerges = automaticLabSubGroupMerges ?? [];
        LabSubGroupMergeDiagnostics = labSubGroupMergeDiagnostics ?? [];
        SuppressedWeeklyLessons = suppressedWeeklyLessons ?? [];
    }

    public bool IsLessonActive(AnyLessonId id)
    {
        if (id.Regularity != LessonRegularity.Weekly)
        {
            return true;
        }

        WeeklyLessonId item = new(id.Id);
        if (SuppressedWeeklyLessons.Contains(item))
        {
            return false;
        }

        return true;
    }

    public static readonly Schedule Empty = new(
        weeklyLessons: [],
        oneTimeLessons: [],
        groups: [],
        teachers: [],
        courses: [],
        periods: []);
}

public readonly struct Accessor<T, TId> : IAccessor<Accessor<T, TId>, T>
{
    static Accessor()
    {
        ScheduleAccessorHelper.AssertIsInt<TId>();
    }

    public readonly TId Id;
    private readonly ImmutableArray<T> Items;

    public Accessor(TId id, ImmutableArray<T> items)
    {
        Id = id;
        Items = items;
    }

    public readonly ref readonly T Item
    {
        get
        {
            var id = Id;
            var index = Unsafe.As<TId, int>(ref id);
            return ref Items.AsSpan()[index];
        }
    }

    static Accessor<T, TId> IAccessor<Accessor<T, TId>, T>.Create(int index, ImmutableArray<T> arr)
    {
        return FromIndex(index, arr);
    }

    public static Accessor<T, TId> FromIndex(int index, ImmutableArray<T> arr)
    {
        var id = Unsafe.As<int, TId>(ref index);
        return FromId(id, arr);
    }

    public static Accessor<T, TId> FromId(TId id, ImmutableArray<T> arr)
    {
        return new(id, arr);
    }
}

[AutoConstructor]
public readonly partial struct RefAccessor<T, TRef, TId>
    : IAccessor<RefAccessor<T, TRef, TId>, T>
    where TRef : ILessonRef<TRef, T>, allows ref struct
{
    private readonly Accessor<T, TId> _impl;

    public TRef Item => TRef.Create(in _impl.Item);
    public TId Id => _impl.Id;

    static RefAccessor<T, TRef, TId> IAccessor<RefAccessor<T, TRef, TId>, T>.Create(int index, ImmutableArray<T> arr)
    {
        return FromIndex(index, arr);
    }

    public static RefAccessor<T, TRef, TId> FromIndex(int index, ImmutableArray<T> arr)
    {
        var impl = Accessor<T, TId>.FromIndex(index, arr);
        return new(impl);
    }

    public static RefAccessor<T, TRef, TId> FromId(TId id, ImmutableArray<T> arr)
    {
        var impl = Accessor<T, TId>.FromId(id, arr);
        return new(impl);
    }
}

public interface IAccessor<TSelf, T> where TSelf : IAccessor<TSelf, T>
{
    static abstract TSelf Create(int index, ImmutableArray<T> arr);
}

public readonly record struct ScheduleObjectEnumerable<T, TAccessor>
    : IEnumerable<TAccessor>
    where TAccessor : IAccessor<TAccessor, T>
{
    private readonly ImmutableArray<T> _objects;

    public ScheduleObjectEnumerable(ImmutableArray<T> objects)
    {
        _objects = objects;
    }

    public TAccessor First()
    {
        using var e = GetEnumerator();
        if (!e.MoveNext())
        {
            Debug.Assert(false, "First must only be called on a non-empty schedule collection.");
            throw new ScheduleLib.Builders.EmptyScheduleCollectionException(typeof(TAccessor));
        }
        return e.Current;
    }

    public Enumerator GetEnumerator() => new(_objects);
    IEnumerator<TAccessor> IEnumerable<TAccessor>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<TAccessor>
    {
        private readonly ImmutableArray<T> _objects;
        private int _index;

        public Enumerator(ImmutableArray<T> objects)
        {
            _objects = objects;
            _index = -1;
        }

        public bool MoveNext()
        {
            _index++;
            return _index < _objects.Length;
        }

        public void Reset()
        {
            throw new NotImplementedException();
        }

        object? IEnumerator.Current => Current;

        public readonly TAccessor Current
        {
            get
            {
                Debug.Assert(_index >= 0 && _index < _objects.Length);
                int index = _index;
                var ret = TAccessor.Create(index, _objects);
                return ret;
            }
        }

        void IDisposable.Dispose()
        {
        }
    }
}

// Should be source-generated as well.
// This is a crazy amount of complex boilerplate.
public readonly struct AnyLessonAccessor
{
    static AnyLessonAccessor()
    {
        ScheduleAccessorHelper.AssertIsInt<WeeklyLessonId>();
        ScheduleAccessorHelper.AssertIsInt<OneTimeLessonId>();
    }

    private readonly AnyLessonId _id;
    private readonly Schedule _arrays;

    internal AnyLessonAccessor(AnyLessonId id, Schedule arrays)
    {
        _id = id;
        _arrays = arrays;
    }

    public AnyLessonAccessor(WeeklyLessonId id, Schedule arrays)
    {
        _id = new(LessonRegularity.Weekly, id.Id);
        _arrays = arrays;
    }

    public AnyLessonAccessor(OneTimeLessonId id, Schedule arrays)
    {
        _id = new(LessonRegularity.OneTime, id.Id);
        _arrays = arrays;
    }

    public bool IsWeekly => Regularity == LessonRegularity.Weekly;
    public bool IsOneTime => Regularity == LessonRegularity.OneTime;
    public LessonRegularity Regularity => _id.Regularity;

    public WeeklyLessonAccessor? Weekly
    {
        get
        {
            if (!IsWeekly)
            {
                return null;
            }
            return WeeklyLessonAccessor.FromIndex(_id.Id, _arrays.WeeklyLessons);
        }
    }

    public OneTimeLessonAccessor? OneTime
    {
        get
        {
            if (!IsOneTime)
            {
                return null;
            }
            return OneTimeLessonAccessor.FromIndex(_id.Id, _arrays.OneTimeLessons);
        }
    }

    public readonly ref readonly LessonData Lesson
    {
        get
        {
            {
                if (Weekly is { } x)
                {
                    return ref x.Ref.Lesson;
                }
            }
            {
                if (OneTime is { } x)
                {
                    return ref x.Ref.Lesson;
                }
            }
            throw Unreachable();
        }
    }

    public AnyLessonId Id => _id;
}

public readonly record struct AllLessonsEnumerable
    : IEnumerable<AnyLessonAccessor>
{
    private readonly Schedule _arrays;

    public AllLessonsEnumerable(Schedule arrays)
    {
        _arrays = arrays;
    }

    public Enumerator GetEnumerator() => new(_arrays);
    IEnumerator<AnyLessonAccessor> IEnumerable<AnyLessonAccessor>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<AnyLessonAccessor>
    {
        private LessonRegularity _regularity;
        private int _index;
        private Schedule _arrays;

        public Enumerator(Schedule arrays)
        {
            _arrays = arrays;
            _regularity = LessonRegularity.Weekly;
            _index = -1;
        }

        public AnyLessonAccessor Current
        {
            get
            {
                var id = new AnyLessonId(_regularity, _index);
                var arrays = _arrays;
                AnyLessonAccessor anyLessonAccessor = new(
                    id,
                    arrays);
                return anyLessonAccessor;
            }
        }

        public bool MoveNext()
        {
            _index++;

            while (true)
            {
                int len;
                switch (_regularity)
                {
                    case LessonRegularity.Weekly:
                        {
                            var arr = _arrays.WeeklyLessons;
                            len = arr.Length;
                            break;
                        }
                    case LessonRegularity.OneTime:
                        {
                            var arr = _arrays.OneTimeLessons;
                            len = arr.Length;
                            break;
                        }
                    default:
                        {
                            return false;
                        }
                }

                if (_index < len)
                {
                    var schedule = _arrays;
                    AnyLessonId id = new(_regularity, _index);
                    bool isLessonActive = schedule.IsLessonActive(id);
                    if (!isLessonActive)
                    {
                        _index++;
                        continue;
                    }
                    return true;
                }
                _regularity++;
                _index = 0;
            }
        }

        public void Dispose()
        {
        }

        public void Reset() => throw new NotSupportedException();
        object? IEnumerator.Current => Current;
    }
}

public readonly record struct WeeklyLessonDate
{
    public readonly Parity Parity;
    public readonly DayOfWeek DayOfWeek;
    public readonly TimeSlot TimeSlot;
    public readonly PeriodId Period;

    public WeeklyLessonDate(
        DayOfWeek dayOfWeek,
        TimeSlot timeSlot,
        PeriodId period,
        Parity parity = Parity.EveryWeek)
    {
        Parity = parity;
        DayOfWeek = dayOfWeek;
        TimeSlot = timeSlot;
        Period = period;
    }
}

public readonly record struct OneTimeLessonDate
{
    public readonly DateOnly Date;
    public readonly TimeSlot TimeSlot;

    public OneTimeLessonDate(DateOnly date, TimeSlot timeSlot)
    {
        Date = date;
        TimeSlot = timeSlot;
    }
}

[InlineArray(_Capacity)]
internal struct LessonGroupsImpl
{
    internal const int _Capacity = 16;
    public GroupId _value;
}

public struct LessonGroups : IEnumerable<GroupId>, IEquatable<LessonGroups>
{
    private LessonGroupsImpl _impl;

    public GroupId this[int index]
    {
        readonly get => _impl[index];
        set => _impl[index] = value;
    }

    public LessonGroups()
    {
        for (int i = 0; i < Capacity; i++)
        {
            this[i] = GroupId.Invalid;
        }
    }

    public readonly GroupId Group0 => this[0];

    public readonly int Capacity => LessonGroupsImpl._Capacity;

    public readonly bool IsSingleGroup => this[1] == GroupId.Invalid;

    public readonly bool IsEmpty => Group0.IsInvalid;

    public readonly int Count
    {
        get
        {
            for (int i = 0; i < Capacity; i++)
            {
                if (this[i] == GroupId.Invalid)
                {
                    return i;
                }
            }
            return Capacity;
        }
    }

    public void Add(GroupId id)
    {
        int count = Count;
        if (count == Capacity)
        {
            string message = $"Can't add more than {Capacity} groups per lesson";
            Debug.Fail(message);
        }
        this[count] = id;
    }

    public readonly bool Contains(GroupId id)
    {
        foreach (var groupId in this)
        {
            if (groupId == id)
            {
                return true;
            }
        }
        return false;
    }

    public readonly Enumerator GetEnumerator() => new(this);
    IEnumerator<GroupId> IEnumerable<GroupId>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public readonly LessonGroups Ordered()
    {
        var copy = this;
        var span = MemoryMarshal.CreateSpan(ref copy._impl._value, Count);
        span.Sort((a, b) => a.Value - b.Value);
        return copy;
    }

    public struct Enumerator : IEnumerator<GroupId>
    {
        private readonly LessonGroups _groups;
        private int _index;

        public Enumerator(LessonGroups groups)
        {
            _groups = groups;
            _index = -1;
        }

        public GroupId Current => _groups[_index];

        public bool MoveNext()
        {
            _index++;
            return _index < _groups.Count;
        }

        public void Dispose()
        {
        }

        public void Reset() => throw new NotImplementedException();
        object? IEnumerator.Current => Current;
    }

    public bool Equals(LessonGroups other) => this == other;

    public override bool Equals(object? o)
    {
        if (!(o is LessonGroups other))
        {
            return false;
        }

        if (this == other)
        {
            return true;
        }

        return false;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var group in this)
        {
            hash.Add(group);
        }
        return hash.ToHashCode();
    }

    public static bool operator ==(in LessonGroups a, in LessonGroups b)
    {
        var count = a.Count;
        if (count != b.Count)
        {
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    public static bool operator !=(in LessonGroups a, in LessonGroups b) => !(a == b);
}

public static class LessonGroupsHelper
{
    // TODO: reuse sb
    public static string ToString(this in LessonGroups groups, Schedule schedule)
    {
        StringBuilder groupName = new();
        var groupList = new ListStringBuilder(groupName, ", ");
        foreach (var groupId in groups)
        {
            var name = schedule.Get(groupId).Name;
            groupList.Append(name);
        }
        return groupName.ToString();
    }

    public static bool IsSetEquals(this in LessonGroups a, in LessonGroups b)
    {
        foreach (var groupId in a)
        {
            if (!b.Contains(groupId))
            {
                return false;
            }
        }
        foreach (var groupId in b)
        {
            if (!a.Contains(groupId))
            {
                return false;
            }
        }
        return true;
    }

    public static bool IsSubSetOf(this in LessonGroups a, in LessonGroups b)
    {
        foreach (var groupId in a)
        {
            if (!b.Contains(groupId))
            {
                return false;
            }
        }
        return true;
    }
}

public readonly record struct CourseId(int Id)
{
    public static CourseId Invalid => new(-1);
    public bool IsInvalid => this == Invalid;
}

public readonly record struct Course
{
    public string FullName => Names[0];

    /// <summary>
    /// Sorted from longest to least long.
    /// </summary>
    public readonly ImmutableArray<string> Names;

    public Course(ImmutableArray<string> names)
    {
        Names = names;
    }
}

public readonly record struct LessonData
{
    // Always ordered with .Ordered()
    public readonly LessonGroups Groups;
    public readonly CourseId Course;

    // Compared by sequence, so that equal lessons with distinct arrays are equal.
    private readonly SequenceComparableImmutableArray<TeacherId> _teachers;

    public readonly RoomId Room;
    public readonly LessonType Type;
    public readonly SubGroup SubGroup;
    public readonly Specialization Specialization;
    public readonly Alternative Alternative;

    public LessonData(
        LessonGroups groups,
        CourseId course,
        ImmutableArray<TeacherId> teachers,
        RoomId room,
        LessonType type,
        SubGroup subGroup = default,
        Specialization specialization = default,
        Alternative alternative = default)
    {
        Groups = groups;
        Course = course;
        _teachers = new(teachers);
        Room = room;
        Type = type;
        SubGroup = subGroup;
        Specialization = specialization;
        Alternative = alternative;
    }

    public ImmutableArray<TeacherId> Teachers => _teachers.Array;
    public GroupId Group => Groups.Group0;

    public LessonData WithGroupsAndSubGroup(LessonGroups groups, SubGroup subGroup)
    {
        return new(
            groups: groups,
            course: Course,
            teachers: Teachers,
            room: Room,
            type: Type,
            subGroup: subGroup,
            specialization: Specialization,
            alternative: Alternative);
    }
}

/// <summary>
/// Closed set on purpose: no extensible-dimension support, just an abstraction
/// so the per-site dimension loops stay unified.
/// </summary>
public enum PartitionDimension
{
    SubGroup,
    Specialization,
    Alternative,
}

/// <summary>
/// Wraps a string for now; every dimension type converts implicitly.
/// A null value means "all".
/// </summary>
public readonly record struct PartitionKey
{
    public readonly string? Value { get; }

    public PartitionKey(string? value)
    {
        Debug.Assert(value != "");
        Value = value;
    }

    public static implicit operator PartitionKey(SubGroup subGroup) => new(subGroup.Value);
    public static implicit operator PartitionKey(Specialization specialization) => new(specialization.Value);
    public static implicit operator PartitionKey(Alternative alternative) => new(alternative.Value);
}

public static class PartitionDimensions
{
    public static ReadOnlySpan<PartitionDimension> All
    {
        get
        {
            return
            [
                PartitionDimension.SubGroup,
                PartitionDimension.Specialization,
                PartitionDimension.Alternative,
            ];
        }
    }

    public static ReadOnlySpan<PartitionDimension> DisplayOrder
    {
        get
        {
            return
            [
                PartitionDimension.Alternative,
                PartitionDimension.Specialization,
                PartitionDimension.SubGroup,
            ];
        }
    }
}

/// <summary>
/// Used wherever equality or grouping must consider all fields. Not serialized.
/// </summary>
public readonly record struct GroupPartitionKey(
    SubGroup SubGroup,
    Specialization Specialization,
    Alternative Alternative = default)
{
    public static GroupPartitionKey All
    {
        get
        {
            return new(
                SubGroup.All,
                Specialization.All,
                Alternative.All);
        }
    }
}

public static class LessonDataExtensions
{
    extension(in LessonData lesson)
    {
        public GroupPartitionKey GroupPartitionKey
        {
            get
            {
                return new(
                    lesson.SubGroup,
                    lesson.Specialization,
                    lesson.Alternative);
            }
        }
    }

    extension(in GroupPartitionKey key)
    {
        public PartitionKey GetPartitionDimension(PartitionDimension dimension)
        {
            return dimension switch
            {
                PartitionDimension.SubGroup => key.SubGroup,
                PartitionDimension.Specialization => key.Specialization,
                PartitionDimension.Alternative => key.Alternative,
                _ => throw Unreachable(),
            };
        }

        /// <summary>Null when the key targets everything.</summary>
        public string? ToDisplayString(string separator = ", ")
        {
            var parts = new List<string>(3);
            if (key.Alternative.Value is { } a)
            {
                parts.Add(a);
            }
            if (key.Specialization.Value is { } s)
            {
                parts.Add(s);
            }
            if (key.SubGroup.Value is { } subGroup)
            {
                parts.Add(subGroup);
            }

            if (parts.Count == 0)
            {
                return null;
            }

            return string.Join(separator, parts);
        }
    }
}

public enum LessonRegularity
{
    Weekly,
    OneTime,
    Count,
}

public struct OneForEachLessonRegularity<T>
{
    public T Weekly;
    public T OneTime;
}

public static class LessonRegularityHelper
{
    public static ref T Ref<T>(this ref OneForEachLessonRegularity<T> x, LessonRegularity r)
    {
        switch (r)
        {
            case LessonRegularity.OneTime:
                return ref x.OneTime;
            case LessonRegularity.Weekly:
                return ref x.Weekly;
            default:
                throw Unreachable();
        }
    }
}

public readonly record struct AnyLessonId(LessonRegularity Regularity, int Id);

public readonly record struct WeeklyLessonId(int Id)
{
    public AnyLessonId AsAny() => new(LessonRegularity.Weekly, Id);
}

public readonly record struct OneTimeLessonId(int Id)
{
    public AnyLessonId AsAny() => new(LessonRegularity.OneTime, Id);
}

public readonly record struct LessonBase
{
    public readonly LessonData Data;

    public LessonBase(LessonData data)
    {
        Data = data;
    }
}

public readonly record struct WeeklyLesson
{
    public readonly LessonBase Base;
    public readonly WeeklyLessonDate Date;

    public WeeklyLesson(LessonBase @base, WeeklyLessonDate date)
    {
        Base = @base;
        Date = date;
    }
}

public readonly record struct OneTimeLesson
{
    public readonly LessonBase Base;
    public readonly OneTimeLessonDate Date;

    public OneTimeLesson(LessonBase @base, OneTimeLessonDate date)
    {
        Base = @base;
        Date = date;
    }
}

public interface ILessonRef<TSelf, T>
    where TSelf : ILessonRef<TSelf, T>, allows ref struct
{
    static abstract TSelf Create(ref readonly T lesson);
}

public readonly ref struct WeeklyLessonRef : ILessonRef<WeeklyLessonRef, WeeklyLesson>
{
    private readonly ref readonly WeeklyLesson _lesson;

    public WeeklyLessonRef(ref readonly WeeklyLesson lesson)
    {
        _lesson = ref lesson;
    }

    public readonly ref readonly LessonData Lesson => ref _lesson.Base.Data;
    public readonly ref readonly WeeklyLessonDate Date => ref _lesson.Date;

    public static WeeklyLessonRef Create(ref readonly WeeklyLesson lesson) => new(in lesson);
}

public readonly ref struct OneTimeLessonRef : ILessonRef<OneTimeLessonRef, OneTimeLesson>
{
    private readonly ref readonly OneTimeLesson _lesson;

    public OneTimeLessonRef(ref readonly OneTimeLesson lesson)
    {
        _lesson = ref lesson;
    }

    public readonly ref readonly LessonData Lesson => ref _lesson.Base.Data;
    public readonly ref readonly OneTimeLessonDate Date => ref _lesson.Date;
    public static OneTimeLessonRef Create(ref readonly OneTimeLesson lesson) => new(in lesson);
}

public enum LessonType
{
    None = -1,
    Lab,
    Seminar,
    Curs,
    Prelegere,
    Exam,
    Consultation,
    Custom,
    Unspecified,
    Count,
}

public readonly record struct SubGroup
{
    public static SubGroup CreateNumeric(int i)
    {
        string value = NumberHelper.ToRoman(i);
        SubGroup subGroup = new(value);
        return subGroup;
    }

    public readonly string? Value { get; }

    public SubGroup(string? value)
    {
        Debug.Assert(value != "");
        Value = value;
    }

    public static SubGroup All => new(null!);
}

/// <summary>
/// <see cref="All"/> means the lesson carries no specialization restriction.
/// Backed by a string, because schedule sources may add new names over time.
/// Known values live as extension properties on this type in ScheduleDefaults;
/// only the unset marker stays here because Core logic depends on it.
/// </summary>
public readonly record struct Specialization
{
    public readonly string? Value { get; }

    public Specialization(string? value)
    {
        Debug.Assert(value != "");
        Value = value;
    }

    public static Specialization All => new(null!);
}

/// <summary>
/// A restriction of a lesson to one alternative of a student choice dimension,
/// such as elective courses between which students pick one.
/// <see cref="All"/> means the lesson carries no alternative restriction.
/// Backed by a string, because the choices are configured per schedule.
/// </summary>
public readonly record struct Alternative
{
    public readonly string? Value { get; }

    public Alternative(string? value)
    {
        Debug.Assert(value != "");
        Value = value;
    }

    public static Alternative All => new(null!);
}

/// <summary>
/// Thin forwards over the built-in specialization values: the canonical
/// known-value accessors are extension properties on <see cref="Specialization"/>
/// in ScheduleDefaults, but prefix matching and classification run inside Core
/// (and OnlineRegistry cannot reference ScheduleDefaults back), so the
/// aggregate lookup surface stays here.
/// </summary>
public static class Specializations
{
    public static readonly ImmutableArray<Specialization> AllKnown =
    [
        new("AG"),
        new("Algoritmica Grafurilor"),
        new("CV"),
        new("DezvoltareaAplicatiilor"),
        new("DJ"),
        new("GA2D"),
        new("GA3D"),
        new("Logica"),
        new("React"),
        new("Spring"),
        new("SSI"),
        new("UI"),
    ];

    public static bool TryFromValue(string? value, out Specialization specialization)
    {
        if (value is null)
        {
            specialization = default;
            return false;
        }
        foreach (var candidate in AllKnown)
        {
            if (string.Equals(
                    candidate.Value,
                    value,
                    StringComparison.Ordinal))
            {
                specialization = candidate;
                return true;
            }
        }
        specialization = default;
        return false;
    }

    /// <summary>
    /// Chained built-in <c>||</c> registry <c>TryFromValue</c> checks stay here so call sites
    /// don't inline the double disjunction.
    /// </summary>
    public static bool TryResolveSpecialization(
        string? value,
        SpecializationRegistry? registry,
        out Specialization specialization)
    {
        if (TryFromValue(value, out specialization))
        {
            return true;
        }
        if (registry is not null
            && registry.TryFromValue(value, out specialization))
        {
            return true;
        }
        specialization = default;
        return false;
    }
}

public readonly record struct GroupId(int Value) : IComparable<GroupId>
{
    public static GroupId Invalid => new(-1);
    public bool IsInvalid => this == Invalid;
    public int CompareTo(GroupId other) => Value.CompareTo(other.Value);
}

public readonly record struct RoomId(string? Id)
{
    public static RoomId Invalid => new(null!);
    public bool IsValid => this != Invalid;
}

public readonly record struct TeacherId(int Id)
{
}

public enum QualificationType
{
    Licenta,
    Master,
    Doctor,
    Count,
    Invalid = -1,
}

public enum Language
{
    None = -1,
    Ro,
    Ru,
    En,
    Count,
}

public readonly record struct Faculty(string Name);

public readonly record struct Specialty(string? Name);

public readonly record struct Grade(int Value)
{
    public static Grade Invalid => new(-1);
}

public enum AttendanceMode
{
    Zi,
    FrecventaRedusa,
    DualZi,
    DualFr,
    Count,
    Invalid = -1,
}

public static class AttendanceModeHelper
{
    public static bool IsZi(this AttendanceMode mode) =>
        mode is AttendanceMode.Zi or AttendanceMode.DualZi;

    public static bool IsFr(this AttendanceMode mode) =>
        mode is AttendanceMode.FrecventaRedusa or AttendanceMode.DualFr;

    public static bool IsDual(this AttendanceMode mode) =>
        mode is AttendanceMode.DualZi or AttendanceMode.DualFr;

    public static AttendanceMode FromFlags(bool isFr, bool isDual)
    {
        return (isFr, isDual) switch
        {
            (false, false) => AttendanceMode.Zi,
            (true, false) => AttendanceMode.FrecventaRedusa,
            (false, true) => AttendanceMode.DualZi,
            (true, true) => AttendanceMode.DualFr,
        };
    }
}

public record struct OneForEachAttendanceMode<T>
{
    public required T Zi;
    public required T FrecventaRedusa;
    public T DualZi;
    public T DualFr;

    public T this[AttendanceMode mode]
    {
        readonly get
        {
            return mode switch
            {
                AttendanceMode.Zi => Zi,
                AttendanceMode.FrecventaRedusa => FrecventaRedusa,
                AttendanceMode.DualZi => DualZi,
                AttendanceMode.DualFr => DualFr,
                _ => throw new ArgumentOutOfRangeException(nameof(mode)),
            };
        }
        set
        {
            switch (mode)
            {
                case AttendanceMode.Zi:
                    {
                        Zi = value;
                        break;
                    }
                case AttendanceMode.FrecventaRedusa:
                    {
                        FrecventaRedusa = value;
                        break;
                    }
                case AttendanceMode.DualZi:
                    {
                        DualZi = value;
                        break;
                    }
                case AttendanceMode.DualFr:
                    {
                        DualFr = value;
                        break;
                    }
                default:
                    {
                        throw new ArgumentOutOfRangeException(nameof(mode));
                    }
            }
        }
    }
}

[Flags]
public enum AttendanceModeFlags
{
    None,
    Zi = 1 << AttendanceMode.Zi,
    FrecventaRedusa = 1 << AttendanceMode.FrecventaRedusa,
    DualZi = 1 << AttendanceMode.DualZi,
    DualFr = 1 << AttendanceMode.DualFr,
}

public static class AttendanceModeFlagsHelper
{
    public static bool Has(this AttendanceModeFlags flags, AttendanceMode mode)
    {
        if (mode < AttendanceMode.Zi)
        {
            return false;
        }

        if (mode >= AttendanceMode.Count)
        {
            return false;
        }

        var modeFlag = (AttendanceModeFlags) (1 << (int) mode);
        if ((flags & modeFlag) != 0)
        {
            return true;
        }

        return false;
    }
}

public sealed class Group
{
    /// <summary>
    /// Does not contain the language
    /// </summary>
    public readonly string Name;

    public readonly Grade Grade;
    public readonly int GroupNumber;
    public readonly QualificationType QualificationType;
    public readonly Faculty Faculty;
    public readonly AttendanceMode AttendanceMode;
    public readonly Specialty Specialty;
    public readonly Language Language;

    public Group(
        string name,
        Grade grade,
        int groupNumber,
        QualificationType qualificationType,
        Faculty faculty,
        AttendanceMode attendanceMode,
        Language language,
        Specialty specialty = default)
    {
        Name = name;
        Grade = grade;
        GroupNumber = groupNumber;
        QualificationType = qualificationType;
        Faculty = faculty;
        AttendanceMode = attendanceMode;
        Language = language;
        Specialty = specialty;
    }

    public GroupCategory Category => new(Grade, Faculty, AttendanceMode, QualificationType);
}

public readonly record struct GroupCategory
{
    public readonly Grade Grade;
    public readonly Faculty Faculty;
    public readonly AttendanceMode AttendanceMode;
    public readonly QualificationType QualificationType;

    public GroupCategory(
        Grade grade,
        Faculty faculty,
        AttendanceMode attendanceMode,
        QualificationType qualificationType)
    {
        Grade = grade;
        Faculty = faculty;
        AttendanceMode = attendanceMode;
        QualificationType = qualificationType;
    }
}

public sealed class Teacher
{
    // As an idea: save the origin of the value (stack trace + way to see it)
    public readonly PersonName PersonName;
    public readonly PersonContacts Contacts;

    public Teacher(PersonName personName, PersonContacts contacts)
    {
        PersonName = personName;
        Contacts = contacts;
    }
}

public readonly struct PersonName
{
    public readonly NameParts<OptionalNamePart> FirstName;

    // One is required
    public readonly LastName LastName;

    public PersonName(NameParts<OptionalNamePart> firstName, LastName lastName)
    {
        FirstName = firstName;
        LastName = lastName;
    }

    public NameFields AsNameFields()
    {
        var nameFields = new NameFields
        {
            FirstName = FirstName.Map(x => x.Longer),
            LastName = LastName,
        };
        return nameFields;
    }

    public override string ToString()
    {
        var f = AsNameFields();
        return f.ToString();
    }
}

public readonly struct PersonContacts
{
    public readonly string? PersonalEmail;
    public readonly string? CorporateEmail;
    public readonly string? PhoneNumber;

    public PersonContacts(
        string? personalEmail = null,
        string? corporateEmail = null,
        string? phoneNumber = null)
    {
        PersonalEmail = personalEmail;
        CorporateEmail = corporateEmail;
        PhoneNumber = phoneNumber;
    }
}

public static class ScheduleAccessorHelper
{
    public static Group Get(this Schedule schedule, GroupId id) => schedule.Groups[id.Value];
    public static Course Get(this Schedule schedule, CourseId id) => schedule.Courses[id.Id];

    public static Teacher Get(this Schedule schedule, TeacherId id)
    {
        return schedule.Teachers[id.Id];
    }

    public static string Get(this Schedule schedule, RoomId id)
    {
        Debug.Assert(id.IsValid);
        _ = schedule;
        return id.Id!;
    }

    public static WeeklyLessonAccessor Get(this Schedule schedule, WeeklyLessonId id)
    {
        return WeeklyLessonAccessor.FromId(id, schedule.WeeklyLessons);
    }

    public static OneTimeLessonAccessor Get(this Schedule schedule, OneTimeLessonId id)
    {
        return OneTimeLessonAccessor.FromId(id, schedule.OneTimeLessons);
    }

    public static AnyLessonAccessor Get(this Schedule schedule, AnyLessonId id)
    {
        return new AnyLessonAccessor(id, schedule);
    }

    public static Period Get(this Schedule schedule, PeriodId id)
    {
        Debug.Assert(id.IsSpecified);
        return schedule.Periods[id.Value];
    }

    // TODO: Find a way to automatically generate wrapper types for these so they aren't as complex.
    public static ScheduleObjectEnumerable<Course, Accessor<Course, CourseId>> EnumerateCourses(this Schedule schedule)
    {
        return new(schedule.Courses);
    }

    public static ScheduleObjectEnumerable<Group, Accessor<Group, GroupId>> EnumerateGroups(this Schedule schedule)
    {
        return new(schedule.Groups);
    }

    public static ScheduleObjectEnumerable<Teacher, Accessor<Teacher, TeacherId>> EnumerateTeachers(
        this Schedule schedule)
    {
        return new(schedule.Teachers);
    }

    public static ScheduleObjectEnumerable<Period, Accessor<Period, PeriodId>> EnumeratePeriods(this Schedule schedule)
    {
        return new(schedule.Periods);
    }

    public static IEnumerable<WeeklyLessonAccessor> EnumerateWeeklyLessons(this Schedule schedule)
    {
        for (var index = 0; index < schedule.WeeklyLessons.Length; index++)
        {
            var id = new AnyLessonId(LessonRegularity.Weekly, index);
            if (schedule.IsLessonActive(id))
            {
                var lessonId = new WeeklyLessonId(index);
                yield return WeeklyLessonAccessor.FromId(lessonId, schedule.WeeklyLessons);
            }
        }
    }

    public static ScheduleObjectEnumerable<OneTimeLesson, OneTimeLessonAccessor> EnumerateOneTimeLessons(
        this Schedule schedule)
    {
        return new(schedule.OneTimeLessons);
    }

    public static AllLessonsEnumerable EnumerateAllLessons(this Schedule schedule)
    {
        return new(schedule);
    }

    public static TimeSlot GetTimeSlot(this AnyLessonAccessor lesson)
    {
        if (lesson.Weekly is { } weekly)
        {
            return weekly.Date.TimeSlot;
        }
        if (lesson.OneTime is { } oneTime)
        {
            return oneTime.Date.TimeSlot;
        }
        throw Unreachable();
    }

    internal static void AssertIsInt<T>()
    {
        Debug.Assert(Marshal.SizeOf<T>() == sizeof(int));
    }

    internal static int ToStoredId<TId>(TId id)
    {
        return Unsafe.As<TId, int>(ref id);
    }

    // TODO: Move this to cached service
    public static SubGroupsByGroup SubGroupsByGroup(this Schedule schedule)
    {
        var result = new SubGroupsByGroup();
        foreach (var group in schedule.EnumerateGroups())
        {
            result.Add(group.Id, new());
        }
        foreach (var lesson in schedule.EnumerateAllLessons())
        {
            foreach (var g in lesson.Lesson.Groups)
            {
                result[g].Add(lesson.Lesson.SubGroup);
            }
        }
        return result;
    }
}

public sealed class SubGroupsByGroup : Dictionary<GroupId, HashSet<SubGroup>>
{
}

[AutoConstructor]
public readonly partial struct WeeklyLessonAccessor : IAccessor<WeeklyLessonAccessor, WeeklyLesson>
{
    private readonly RefAccessor<WeeklyLesson, WeeklyLessonRef, WeeklyLessonId> _impl;

    public readonly WeeklyLessonId Id => _impl.Id;
    public readonly WeeklyLessonRef Ref => _impl.Item;
    public readonly ref readonly LessonData Lesson => ref Ref.Lesson;
    public readonly ref readonly WeeklyLessonDate Date => ref Ref.Date;

    public static WeeklyLessonAccessor FromId(WeeklyLessonId id, ImmutableArray<WeeklyLesson> arr)
    {
        var r = RefAccessor<WeeklyLesson, WeeklyLessonRef, WeeklyLessonId>.FromId(id, arr);
        return new(r);
    }

    static WeeklyLessonAccessor IAccessor<WeeklyLessonAccessor, WeeklyLesson>.Create(
        int index,
        ImmutableArray<WeeklyLesson> arr)
    {
        return FromIndex(index, arr);
    }

    public static WeeklyLessonAccessor FromIndex(int index, ImmutableArray<WeeklyLesson> arr)
    {
        var r = RefAccessor<WeeklyLesson, WeeklyLessonRef, WeeklyLessonId>.FromIndex(index, arr);
        return new(r);
    }
}

[AutoConstructor]
public readonly partial struct OneTimeLessonAccessor : IAccessor<OneTimeLessonAccessor, OneTimeLesson>
{
    private readonly RefAccessor<OneTimeLesson, OneTimeLessonRef, OneTimeLessonId> _impl;

    public readonly OneTimeLessonId Id => _impl.Id;
    public readonly OneTimeLessonRef Ref => _impl.Item;
    public readonly ref readonly LessonData Lesson => ref Ref.Lesson;
    public readonly ref readonly OneTimeLessonDate Date => ref Ref.Date;

    public static OneTimeLessonAccessor FromId(OneTimeLessonId id, ImmutableArray<OneTimeLesson> arr)
    {
        var r = RefAccessor<OneTimeLesson, OneTimeLessonRef, OneTimeLessonId>.FromId(id, arr);
        return new(r);
    }

    static OneTimeLessonAccessor IAccessor<OneTimeLessonAccessor, OneTimeLesson>.Create(
        int index,
        ImmutableArray<OneTimeLesson> arr)
    {
        return FromIndex(index, arr);
    }

    public static OneTimeLessonAccessor FromIndex(int index, ImmutableArray<OneTimeLesson> arr)
    {
        var r = RefAccessor<OneTimeLesson, OneTimeLessonRef, OneTimeLessonId>.FromIndex(index, arr);
        return new(r);
    }
}
