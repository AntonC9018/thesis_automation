using System.Collections.Immutable;
using System.Diagnostics;
using Anton.Utilities;

namespace ScheduleLib.Generation;

public sealed class DayNameProvider
{
    public string GetDayName(DayOfWeek day)
    {
        return Names[(int) day];
    }

    private static string[] CreateNames()
    {
        var arr = OneForEach.Enum<DayOfWeek>()
            .CreateArray<string>();

        void Set(DayOfWeek day, string name)
        {
            arr[day] = name;
        }

        Set(DayOfWeek.Monday, "Luni");
        Set(DayOfWeek.Tuesday, "Marţi");
        Set(DayOfWeek.Wednesday, "Miercuri");
        Set(DayOfWeek.Thursday, "Joi");
        Set(DayOfWeek.Friday, "Vineri");
        Set(DayOfWeek.Saturday, "Sâmbătă");
        Set(DayOfWeek.Sunday, "Duminică");
        Debug.Assert(arr.Storage.None(x => x is null));
        return arr.Storage;
    }

    private static readonly ImmutableArray<string> _Names = [.. CreateNames()];
    public readonly ImmutableArray<string> Names = _Names;
}

public sealed class TimeSlotDisplayHandler
{
    public string IndexDisplay(int timeSlotIndex)
    {
        return NumberHelper.ToRoman(timeSlotIndex + 1);
    }

    public string IntervalDisplay(TimeSlotInterval i)
    {
        return $"{i.Start.Hour}:{i.Start.Minute:00}-{i.End.Hour}:{i.End.Minute:00}";
    }
}

public sealed class SubGroupNumberDisplayHandler
{
    public string? Get(SubGroup n)
    {
        return n.Value;
    }
}

public sealed class ParityDisplayHandler
{
    public string? Get(Parity p)
    {
        return p switch
        {
            Parity.EvenWeek => "par",
            Parity.OddWeek => "impar",
            _ => null,
        };
    }
}

public static class LessonTypeConstants
{
    private static string[] CreateNames()
    {
        var ret = new string[5];

        void Set(LessonType t, string name)
        {
            ret[(int) t] = name;
        }

        Set(LessonType.Curs, "curs");
        Set(LessonType.Lab, "lab");
        Set(LessonType.Seminar, "sem");
        Set(LessonType.Prelegere, "prel");
        Set(LessonType.Exam, "exam");
        Debug.Assert(ret.None(x => x is null));
        return ret;
    }

    public static readonly ImmutableArray<string> Names = [.. CreateNames()];
}

public sealed class LessonTypeDisplayHandler
{
    public string? Get(LessonType type)
    {
        var names = LessonTypeConstants.Names;
        int lessonTypeIndex = (int) type;
        if (lessonTypeIndex >= names.Length)
        {
            return null;
        }

        return names[lessonTypeIndex];
    }
}
