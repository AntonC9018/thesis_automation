using System.Collections.Immutable;
using Anton.Utilities;

namespace ScheduleLib.OnlineRegistry;

/// <summary>Projects canonical subgroup attendance onto confirmed whole-group labs.</summary>
public static class AttendanceLabMerges
{
    private readonly record struct AttendanceDateColumn(AttendanceDate Date, int Position);

    internal static bool TryDestination(
        Schedule schedule,
        IReadOnlyList<RegistryLabMergeRule> rules,
        StudentsLookupKey source,
        out GroupPartitionKey destination)
    {
        destination = source.GroupPartition with
        {
            SubGroup = SubGroup.All,
        };

        bool IsUnsupportedLabSource()
        {
            if (source.LessonType != LessonType.Lab)
            {
                return true;
            }

            if (!source.Groups.IsSingleGroup)
            {
                return true;
            }

            if (source.GroupPartition.SubGroup.Value is not { } subgroup)
            {
                return true;
            }

            if (NumberHelper.FromRoman(subgroup) is null)
            {
                return true;
            }

            return false;
        }

        if (IsUnsupportedLabSource())
        {
            return false;
        }

        var group = source.Groups[0];
        var partition = source.GroupPartition;
        var automatic = schedule.AutomaticLabSubGroupMerges.Any(merge =>
        {
            if (merge.Course != source.CourseId)
            {
                return false;
            }
            if (merge.Group != group)
            {
                return false;
            }
            if (merge.Specialization != partition.Specialization)
            {
                return false;
            }

            if (merge.Alternative == partition.Alternative)
            {
                return true;
            }

            return false;
        });
        if (!automatic
            && RegistryLabMerges.Find(
                rules,
                schedule,
                source.CourseId,
                source.Groups,
                destination) is null)
        {
            return false;
        }

        bool HasMatchingWeeklySourceLab(WeeklyLesson item)
        {
            if (item.Base.Data.Course != source.CourseId)
            {
                return false;
            }
            if (!item.Base.Data.Groups.IsSingleGroup)
            {
                return false;
            }
            if (item.Base.Data.Groups[0] != group)
            {
                return false;
            }
            if (item.Base.Data.Type != LessonType.Lab)
            {
                return false;
            }
            if (item.Base.Data.GroupPartitionKey == partition)
            {
                return true;
            }

            return false;
        }

        bool IsSurvivingAutomaticLabMerge(DetectedLabSubGroupMerge merge)
        {
            if (merge.Course != source.CourseId)
            {
                return false;
            }
            if (merge.Group != group)
            {
                return false;
            }
            if (merge.Specialization != partition.Specialization)
            {
                return false;
            }
            if (merge.Alternative != partition.Alternative)
            {
                return false;
            }
            if (merge.SurvivingSubGroup == partition.SubGroup)
            {
                return true;
            }

            return false;
        }

        // Do not invent a source partition merely because a merge exists.
        if (schedule.WeeklyLessons.Any(HasMatchingWeeklySourceLab)
            || schedule.AutomaticLabSubGroupMerges.Any(IsSurvivingAutomaticLabMerge))
        {
            return true;
        }

        return false;
    }

    public static StudentAttendanceList Project(
        StudentAttendanceList attendance,
        Schedule schedule,
        IReadOnlyList<RegistryLabMergeRule> rules)
    {
        var result = attendance.ToDictionary();
        var sources = new Dictionary<StudentsLookupKey, List<StudentAttendanceList.BetterAttendances>>();
        foreach (var entry in attendance.OrderBy(entry => entry.Key.GroupPartition.SubGroup.Value,
                     StringComparer.Ordinal))
        {
            if (!TryDestination(
                    schedule,
                    rules,
                    entry.Key,
                    out var partition))
            {
                continue;
            }

            var key = entry.Key with
            {
                GroupPartition = partition,
            };
            if (result.ContainsKey(key))
            {
                continue; // An explicitly supplied whole-group sheet takes precedence.
            }

            if (!sources.TryGetValue(key, out var lists))
            {
                lists = [];
                sources.Add(key, lists);
            }

            lists.Add(entry.Value);
        }
        foreach (var entry in sources)
        {
            result.Add(entry.Key, Combine(entry.Value));
        }

        return new(result);
    }

    private static StudentAttendanceList.BetterAttendances Combine(
        IReadOnlyList<StudentAttendanceList.BetterAttendances> sources)
    {
        var dated = sources[0].Dates is not null;
        if (sources.Any(source => source.Dates is not null != dated))
        {
            throw new MixedLabAttendanceSourcesException();
        }

        var names = NamesInDb.Create([
            .. sources.SelectMany(source =>
            {
                var orderedNames = source.StudentNames
                    .OrderBy(student => student.Value)
                    .Select(student => student.Key);
                return orderedNames;
            }),
        ]);
        ImmutableArray<AttendanceDate>? dates = null;
        if (dated)
        {
            dates =
            [
                .. sources.SelectMany(source => source.Dates!.Value)
                    .Distinct()
                    .OrderBy(date => date.Year)
                    .ThenBy(date => date.Month)
                    .ThenBy(date => date.Day)
                    .ThenBy(date => date.Time),
            ];
        }

        var dayCount = dates?.Length ?? sources.Max(source => source.Attendance.DayCount);
        var days = ImmutableArray.CreateBuilder<DayAttendanceList>(dayCount);
        for (int index = 0; index < dayCount; index++)
        {
            var marks = ImmutableArray.CreateBuilder<Attendance>(names.Count);
            foreach (var source in sources)
            {
                var day = index;
                if (dates is { } targetDates)
                {
                    var matches = source.Dates!.Value
                        .Select((date, position) => new AttendanceDateColumn(date, position))
                        .Where(column => column.Date == targetDates[index])
                        .ToArray();
                    day = matches.Length == 1 ? matches[0].Position : -1;
                }
                if (day >= 0 && day < source.Attendance.DayCount)
                {
                    marks.AddRange(source.Attendance.Day(day)
                        .AsArray());
                }
                else
                {
                    marks.AddRange(Enumerable.Repeat(Attendance.None, source.StudentNames.Count));
                }
            }
            days.Add(new DayAttendanceList(marks.MoveToImmutable()));
        }
        var attendance = new AttendanceLists(days.MoveToImmutable());
        return new StudentAttendanceList.BetterAttendances(
            Attendance: attendance,
            StudentNames: names,
            Dates: dates,
            IsLabMergeProjection: true);
    }
}
