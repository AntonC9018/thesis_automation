using System.Diagnostics;
using System.Text;
using Anton.Utilities;
using ScheduleLib.Builders;
using ScheduleLib.Generation;
using ScheduleLib.Parsing.CourseName;
using ScheduleLib.Parsing.Lesson;

namespace ScheduleLib.Parsing;

public enum SubGroupStatus
{
    GroupNameIsSubGroup,
    SetFromSubGroup,
}

public sealed class ScheduleImportContext
{
    public IEnumerable<ParsedLesson> ParseLessons(IEnumerable<ReadOnlyMemory<char>> lines)
    {
        using var enumerator = lines.GetEnumerator();
        var parser = ParserFactory.Create();
        parser.Lexer.Reset(enumerator);
        foreach (var lesson in parser.ParseLessons(new StringBuilder()))
        {
            yield return lesson;
        }
    }

    public ScheduleBuilder Schedule { get; }
    public LessonTimeConfig TimeConfig { get; }
    public DayNameParser DayNameParser { get; }
    public CourseNameUnifierModule CourseNameUnifierModule { get; }
    public LessonParserFactory ParserFactory { get; }
    public SubGroupPrefixMatcher SubGroupMatcher { get; }
    public PeriodId CurrentPeriodId { get; private set; } = PeriodId.Unspecified;

    public ScheduleImportContext(
        CourseNameUnifierModule courseNameUnifierModule,
        DayNameParser dayNameParser,
        LessonParserFactory parserFactory,
        ScheduleBuilder schedule,
        LessonTimeConfig timeConfig,
        SpecializationRegistry specializationRegistry,
        SubGroupPrefixMatcher? subGroupMatcher = null)
    {
        CourseNameUnifierModule = courseNameUnifierModule;
        DayNameParser = dayNameParser;
        ParserFactory = parserFactory;
        Schedule = schedule;
        TimeConfig = timeConfig;
        Schedule.SpecializationRegistry = specializationRegistry;
        SubGroupMatcher = subGroupMatcher ?? SubGroupPrefixMatcher.Default;
    }

    public void SetPeriod(PeriodBeginning? period)
    {
        if (period is { } per)
        {
            CurrentPeriodId = Period(per.StartDate);
        }
        else
        {
            CurrentPeriodId = PeriodId.Unspecified;
        }
    }

    public struct CreateParams
    {
        public required DayNameProvider DayNameProvider;
        public required CourseNameUnifierConfig CourseNameUnifierConfig;
        public required LessonParserFactory ParserFactory;
        public SpecializationRegistry? SpecializationRegistry;
        public SubGroupPrefixMatcher? SubGroupMatcher;
    }

    public static ScheduleImportContext Create(CreateParams p)
    {
        var s = new ScheduleBuilder
        {
            ValidationSettings = new()
            {
                SubGroup = SubGroupValidationMode.PossiblyRegisterSubGroup,
            },
        };
        s.EnableLookupModule();
        var timeConfig = LessonTimeConfig.CreateDefault();

        CourseNameUnifierModule courseNameUnifierModule = new(p.CourseNameUnifierConfig);
        var dayNameParser = new DayNameParser(p.DayNameProvider);
        return new ScheduleImportContext(
            schedule: s,
            timeConfig: timeConfig,
            courseNameUnifierModule: courseNameUnifierModule,
            dayNameParser: dayNameParser,
            parserFactory: p.ParserFactory,
            specializationRegistry: p.SpecializationRegistry ?? SpecializationRegistry.Empty,
            subGroupMatcher: p.SubGroupMatcher ?? SubGroupPrefixMatcher.Default);
    }

    public SubGroupStatus SetCommonProps(
        ILessonBuilder<ILessonBuilderModel> builder,
        in ParsedLesson parsedLesson)
    {
        var courseId = GetOrAddCourse(parsedLesson.LessonName);
        builder.Course(courseId);

        if (!parsedLesson.RoomName.IsEmpty)
        {
            var roomId = GetOrAddRoom(parsedLesson.RoomName.ToString());
            builder.Room(roomId);
        }

        foreach (var tname in parsedLesson.TeacherNames)
        {
            var teacherId = GetOrAddTeacher(tname);
            builder.Teacher(teacherId);
        }

        builder.Type(parsedLesson.LessonType);
        builder.Period(CurrentPeriodId);

        // Classify the raw labels now that the lesson's groups are known.
        // At most one subgroup and one specialization may be assigned to a lesson.
        SubGroup? subGroup = null;
        Specialization? specialization = null;
        bool groupNameIsLabel = false;

        if (!parsedLesson.GroupName.IsEmpty)
        {
            LessonParsingHelper.RejectExplicitNonBeginners(parsedLesson.GroupName.Span);
            if (SubGroupMatcher.TryFromNamePrefix(parsedLesson.GroupName.Span, out var group))
            {
                groupNameIsLabel = true;
                var remapped = Schedule.Remappings.RemapSubGroup(group);
                if (Schedule.TryGetSpecialization(remapped, out var spec))
                {
                    specialization = spec;
                }
                else
                {
                    subGroup = remapped;
                }
            }
            else
            {
                // Future specialization labels are registered by their complete
                // name, not by the built-in abbreviation table.
                var parsedSubGroup = new SubGroup(parsedLesson.GroupName.ToString());
                var remapped = Schedule.Remappings.RemapSubGroup(parsedSubGroup);
                if (Schedule.TryGetSpecialization(remapped, out var spec))
                {
                    groupNameIsLabel = true;
                    specialization = spec;
                }
            }
        }

        if (!parsedLesson.PartitionHint.IsEmpty)
        {
            LessonParsingHelper.RejectExplicitNonBeginners(parsedLesson.PartitionHint.Span);
            var parsedPartition = new SubGroup(parsedLesson.PartitionHint.ToString());
            var remapped = Schedule.Remappings.RemapSubGroup(parsedPartition);
            if (Schedule.TryGetSpecialization(remapped, out var spec))
            {
                if (specialization is { } prevSpec)
                {
                    throw ConflictingSpecializationException.ForConflictingValues(
                        first: prevSpec.Value,
                        second: spec.Value);
                }
                specialization = spec;
            }
            else
            {
                var label = remapped;
                if (subGroup is { } prevSub)
                {
                    throw ConflictingSubGroupException.ForConflictingValues(first: prevSub.Value, second: label.Value);
                }
                subGroup = label;
            }
        }

        if (subGroup is { } s)
        {
            builder.SubGroup(s);
        }
        if (specialization is { } sp)
        {
            builder.Specialization(sp);
        }

        if (groupNameIsLabel)
        {
            return SubGroupStatus.GroupNameIsSubGroup;
        }

        return SubGroupStatus.SetFromSubGroup;
    }

    public CourseId GetOrAddCourse(ReadOnlyMemory<char> name)
    {
        var ret = CourseNameUnifierModule.FindOrAdd(new()
        {
            Schedule = Schedule,
            CourseName = name,
            ParseOptions = new()
            {
                // Commas are allowed in course names now, apparently.
                IgnorePunctuation = true,
            },
        });
        return ret;
    }

    public TeacherId GetOrAddTeacher(TeacherName name)
    {
        var nameModel = new TeacherBuilderModel.NameModel
        {
            FirstName = name.FirstName.Map(x =>
            {
                var ret = default(OptionalNamePart);
                if (x.IsEmpty)
                {
                    return ret;
                }
                var w = new WordSpan(x.Span);
                if (w.LooksFull)
                {
                    ret.Full = x.ToString();
                    return ret;
                }
                ret.Short = x.ToString();
                return ret;
            }),
            LastName = new(name.LastName.Map(x =>
            {
                if (x.IsEmpty)
                {
                    return null;
                }
                return x.ToString();
            })),
        };

        // Need to remap explicitly, because we do the check for diacritics later.
        _ = Schedule.Remappings.RemapTeacherName(ref nameModel);

        var teacherBuilder = Schedule.Teacher(nameModel);
        var teacher = teacherBuilder.Model;

        var before = teacher.Name.LastName;
        _ = before;

        teacher.Name.LastName.Parts.Update(
            nameModel.LastName.Parts,
            (a, b) =>
            {
                if (a is null)
                {
                    return b;
                }

                if (b is null)
                {
                    return a;
                }

                var ret = DiacriticsHelper.SelectWithDiacritics(a: a, b: b);
                return ret;
            });

        return teacherBuilder.Id;
    }

    public RoomId GetOrAddRoom(string name) => Schedule.Room(name);

    private PeriodId Period(DateOnly start)
    {
        // Currently, assume that periods are going to be ordered.
        var periods = Schedule.Periods.List;
        Debug.Assert(periods.IsSorted(x => x.Start));

        if (periods.Count == 0)
        {
            return CreatePeriod();
        }

        var lastPeriod = periods[^1];
        if (lastPeriod.Start == start)
        {
            OutOfOrderCheck(periods.SkipLast(1), start);
            return new(periods.Count - 1);
        }

        OutOfOrderCheck(periods, start);

        // Maybe want to encapsulate this more, use the builder?
        Debug.Assert(lastPeriod.EndExclusive == default);
        lastPeriod.EndExclusive = start;
        return CreatePeriod();

        [Conditional("DEBUG")]
        static void OutOfOrderCheck(IEnumerable<PeriodBuilderModel> periods, DateOnly start)
        {
            Debug.Assert(periods.All(x => x.Start < start), "Out of order periods not implemented");
        }

        PeriodId CreatePeriod()
        {
            var ret = Schedule.Period(start);
            return ret;
        }
    }

    public void AddOrMergeLesson(ImportedLessonInput input)
    {
        var lesson = input.Lesson;
        var builder = Schedule.DetachedRegularLesson();
        TimeSlot timeSlot;
        if (lesson.StartTime is { } startTime)
        {
            var timeSlotIndex = FindTimeSlotIndex(startTime);
            timeSlot = new(timeSlotIndex);
        }
        else
        {
            timeSlot = input.TimeSlot;
        }

        builder.TimeSlot(timeSlot);
        builder.DayOfWeek(input.Day);
        builder.Parity(lesson.Parity);
        builder.Alternative(input.Alternative);

        bool groupNameHandledAsSubgroup = SetCommonProps(builder, lesson) == SubGroupStatus.GroupNameIsSubGroup;

        if (lesson.GroupName.IsEmpty || groupNameHandledAsSubgroup)
        {
            builder.Groups([.. input.Groups]);
        }
        else
        {
            var group = Schedule.Group(lesson.GroupName.ToString());
            builder.Group(group);
        }

        if (MaybeMergeIntoAnExistingLesson())
        {
            return;
        }

        builder.Attach();
        return;

        bool MaybeMergeIntoAnExistingLesson()
        {
            var schedule = Schedule;
            var lessonsByCourse = schedule.LookupModule!.LessonsByCourse;
            var courseId = builder.Model.General.Course!.Value;
            var existingLessonsOfThisCourse = lessonsByCourse[courseId];

            foreach (var existingLesson in existingLessonsOfThisCourse)
            {
                var model = schedule.WeeklyLessons.Ref(existingLesson.Id);

                var diffMask = new LessonModelDiffMask
                {
                    Parity = true,
                    Day = true,
                    TimeSlot = true,
                    SubGroup = true,
                    Room = true,
                    LessonType = true,
                    Period = true,
                    // Course is not compared: it is already matched by the lookup.
                };
                var diff = LessonBuilderHelper.Diff(
                    a: builder.Model.Data,
                    b: model.Data,
                    diffMask);
                if (diff.TheyDiffer)
                {
                    continue;
                }

                LessonBuilderHelper.Merge(
                    to: ref model.Data,
                    from: builder.Model.Data,
                    new()
                    {
                        Groups = true,
                        Teachers = true,
                    });
                return true;
            }
            return false;
        }
    }

    internal int FindTimeSlotIndex(TimeOnly start)
    {
        var timeSlot = TimeConfig.FindTimeSlotByStartTime(start);
        if (timeSlot is not { } v)
        {
            throw InvalidScheduleDocumentException.ForUnknownTimeSlot(start);
        }
        return v.Index;
    }
}

// TODO: Read the whole table once to find these first.
public sealed class DayNameParser(DayNameProvider p)
{
    private readonly Dictionary<string, DayOfWeek> _days = CreateMappings(p);

    public DayOfWeek? Map(ReadOnlySpan<char> s)
    {
        if (!_days.GetAlternateLookup<ReadOnlySpan<char>>()
                .TryGetValue(s, out var day))
        {
            return null;
        }

        return day;
    }

    private static Dictionary<string, DayOfWeek> CreateMappings(DayNameProvider p)
    {
        var ret = new Dictionary<string, DayOfWeek>(IgnoreDiacriticsAndCaseComparer.Instance);
        for (int index = 0; index < p.Names.Length; index++)
        {
            string name = p.Names[index];
            ret.Add(name, (DayOfWeek) index);

            if (RomanianLanguageHelper.VariantWithOldLetter(name) is { } x)
            {
                ret.Add(x, (DayOfWeek) index);
            }
        }
        return ret;
    }
}

public static class RomanianLanguageHelper
{
    // Romanian special case: â -> î in the middle of the word.
    // This is surprisingly common even though it's wrong.
    public static string? VariantWithOldLetter(string name)
    {
        var middle = name.AsSpan()[1..^1];
        if (!middle.Contains('â'))
        {
            return null;
        }

        return string.Create(
            name.Length,
            middle,
            (output, middle) =>
            {
                Debug.Assert(name.Length <= 256);
                {
                    middle.Replace(
                        output[1..^1],
                        oldValue: 'â',
                        newValue: 'î');
                }
                output[0] = name[0];
                output[^1] = name[^1];
            });
    }
}

public struct PeriodBeginning
{
    public required DateOnly StartDate { get; init; }
}
