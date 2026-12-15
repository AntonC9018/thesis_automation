namespace ScheduleLib.OnlineRegistry;

public sealed class StudentAttendanceDayCountMismatchException(
    string studentName,
    int actualDayCount,
    int expectedDayCount)
    : InvalidOperationException(
        $"Student {studentName} has {actualDayCount} days, expected {expectedDayCount}")
{
    public string StudentName { get; } = studentName;
    public int ActualDayCount { get; } = actualDayCount;
    public int ExpectedDayCount { get; } = expectedDayCount;
}

/// <summary>
/// Two shared attendance sheets both cover a requested parent group,
/// so the rows of that group's students cannot be attributed to one sheet.
/// </summary>
public sealed class OverlappingParentAttendanceSourcesException(
    StudentsLookupKey firstSource,
    StudentsLookupKey secondSource)
    : InvalidOperationException(
        "Two shared attendance sheets cover the same parent group; "
        + "add an attendance sheet for that group alone to identify its students.")
{
    public StudentsLookupKey FirstSource { get; } = firstSource;
    public StudentsLookupKey SecondSource { get; } = secondSource;
}

public sealed class DuplicateAttendanceNameException(string name)
    : InvalidOperationException($"Duplicate name in DB: {name}")
{
    public string Name { get; } = name;
}

/// <summary>
/// Two registry roster students resolve to the same attendance student,
/// typically because they differ only by patronymic.
/// </summary>
public sealed class AmbiguousRegistryStudentException(string firstStudent, string secondStudent)
    : InvalidOperationException(
        $"Registry students {firstStudent} and {secondStudent} both match the same attendance student. Add a student name alias to distinguish them.")
{
    public string FirstStudent { get; } = firstStudent;
    public string SecondStudent { get; } = secondStudent;
}

/// <summary>An attendance source lists the same student (by last and first name) twice.</summary>
public sealed class DuplicateAttendanceStudentException(string student)
    : InvalidOperationException($"Duplicate student name in attendance data: {student}")
{
    public string Student { get; } = student;
}
