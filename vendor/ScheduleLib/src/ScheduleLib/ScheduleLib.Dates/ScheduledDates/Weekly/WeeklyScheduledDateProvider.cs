using System.Collections.Immutable;
using System.Diagnostics;
using Anton.Utilities;

namespace ScheduleLib.Dates;

public interface IWeeklyScheduledDateProvider
{
    IEnumerable<DateOnly> Dates(GetScheduledDatesParams p);

    bool IsHoliday(DateOnly date) => false;
}

public sealed class ManualWeeklyScheduledDateProvider
    : IWeeklyScheduledDateProvider
{
    private readonly ImmutableArray<StudyWeek> _studyWeeks;
    private readonly HolidayPeriod[] _holidays;

    public ManualWeeklyScheduledDateProvider(
        ImmutableArray<StudyWeek> studyWeeks,
        HolidayPeriod[] holidays)
    {
        Debug.Assert(studyWeeks.IsSorted(x => x.MondayDate));
        Debug.Assert(holidays.IsSorted(x => x.Start));

        _studyWeeks = studyWeeks;
        _holidays = holidays;
    }

    public bool IsHoliday(DateOnly date)
    {
        foreach (var holiday in _holidays)
        {
            if (holiday.Start > date)
            {
                return false;
            }

            if (date < holiday.EndExclusive)
            {
                return true;
            }
        }

        return false;
    }

    public IEnumerable<DateOnly> Dates(GetScheduledDatesParams p)
    {
        var e = new DayEnumerator(_studyWeeks, p.Day);
        while (true)
        {
            if (!e.MoveNext())
            {
                yield break;
            }
            if (e.Date < p.From)
            {
                continue;
            }
            break;
        }

        var holidayE = new HolidayChecker(_holidays);
        while (true)
        {
            var ret = e.Date;
            if (ret >= p.To)
            {
                break;
            }
            if (ShouldInclude())
            {
                yield return ret;
            }
            if (!e.MoveNext())
            {
                yield break;
            }
            continue;

            bool ShouldInclude()
            {
                if (!IsParityMatch())
                {
                    return false;
                }

                if (!holidayE.OrderedCheckIsHoliday(ret))
                {
                    return true;
                }

                return false;
            }

            bool IsParityMatch()
            {
                switch (p.Parity)
                {
                    case Parity.EveryWeek:
                        {
                            return true;
                        }
                    case Parity.OddWeek:
                        {
                            return e.Week.IsOddWeek;
                        }
                    case Parity.EvenWeek:
                        {
                            if (!e.Week.IsOddWeek)
                            {
                                return true;
                            }

                            return false;
                        }
                    default:
                        {
                            throw Unreachable();
                        }
                }
            }
        }
    }
}

file struct HolidayChecker
{
    private int _index;
    private readonly HolidayPeriod[] _holidays;

    public HolidayChecker(HolidayPeriod[] holidays)
    {
        Debug.Assert(holidays.IsSorted(x => x.Start));

        _index = 0;
        _holidays = holidays;
    }

    private bool HasValue => _index < _holidays.Length;

    public bool OrderedCheckIsHoliday(DateOnly d)
    {
        while (true)
        {
            if (!HasValue)
            {
                return false;
            }

            var current = _holidays[_index];
            if (current.Start > d)
            {
                return false;
            }
            Debug.Assert(current.Start <= d);
            if (current.EndExclusive > d)
            {
                return true;
            }
            _index++;
        }
    }
}

file struct DayEnumerator
{
    private int _index;
    private readonly ImmutableArray<StudyWeek> _weeks;
    private readonly DayOfWeek _day;

    public DayEnumerator(ImmutableArray<StudyWeek> weeks, DayOfWeek day)
    {
        _index = -1;
        _weeks = weeks;
        _day = day;
    }

    public bool MoveNext()
    {
        _index++;
        return !(_index >= _weeks.Length);
    }

    public readonly StudyWeek Week => _weeks[_index];
    public readonly DateOnly Date => Week.GetDayOfThisWeek(_day);
}
