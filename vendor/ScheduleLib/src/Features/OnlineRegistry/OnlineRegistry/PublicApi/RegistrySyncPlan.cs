using System.Text.Json.Serialization;
using AngleSharp.Dom;
using ScheduleLib.Dates;
using Anton.Utilities.Json;

namespace ScheduleLib.OnlineRegistry;

/// <summary>Reads and submissions are separate so plan construction cannot submit forms.</summary>
public interface IRegistrySyncNavigator
{
    Task<IEnumerable<CourseLink>> GetCourses(Semester semester);
    Task<IEnumerable<GroupLink>> GetGroups(CourseLink course);
    Task<IDocument> GetHtml(Uri uri);
    Task SubmitLesson(IDocument document);
    Task SubmitDelete(IDocument document);

    Task SubmitLesson(IDocument document, Action onSubmissionStarted)
    {
        onSubmissionStarted();
        return SubmitLesson(document);
    }

    Task SubmitDelete(IDocument document, Action onSubmissionStarted)
    {
        onSubmissionStarted();
        return SubmitDelete(document);
    }
}

[JsonConverter(typeof(RegistrySyncActionKindJsonConverter))]
public enum RegistrySyncActionKind
{
    Create,
    Update,
    Delete,
}

public static class RegistrySyncActionKindExtensions
{
    public static string ToLowercaseValue(this RegistrySyncActionKind kind)
    {
        return kind switch
        {
            RegistrySyncActionKind.Create => "create",
            RegistrySyncActionKind.Update => "update",
            RegistrySyncActionKind.Delete => "delete",
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                null),
        };
    }
}

public sealed class RegistrySyncActionKindJsonConverter : WireNameJsonConverter<RegistrySyncActionKind>
{
    protected override string ToWire(RegistrySyncActionKind value) => value.ToLowercaseValue();
}

public sealed class RegistrySyncAction(
    RegistrySyncActionKind kind,
    string destination,
    string course,
    string groups,
    DateTime date,
    string? topic,
    int? attendanceCount,
    bool enabled,
    string? omission,
    Func<CancellationToken, Task> execute)
{
    public RegistrySyncActionKind Kind { get; } = kind;
    public string Destination { get; } = destination;
    public string Course { get; } = course;
    public string Groups { get; } = groups;
    public DateTime Date { get; } = date;
    public string? Topic { get; } = topic;
    public int? AttendanceCount { get; } = attendanceCount;
    public bool Enabled { get; } = enabled;
    public string? Omission { get; } = omission;
    public Task Execute(CancellationToken token) => Enabled ? execute(token) : Task.CompletedTask;
}

/// <summary>Distinguishes failed reads/form preparation from attempted remote submissions.</summary>
public sealed class RegistryActionExecutionException(bool submissionStarted, Exception inner)
    : Exception("Registry action failed.", inner)
{
    public bool SubmissionStarted { get; } = submissionStarted;
}

public static class RegistryActionGuard
{
    public static async Task Run(Func<Action, Task> submit)
    {
        var submissionStarted = false;
        void MarkSubmissionStarted() => submissionStarted = true;
        try
        {
            await submit(MarkSubmissionStarted);
        }
        catch (OperationCanceledException error)
        {
            throw new RegistryActionCancelledException(submissionStarted, error);
        }
        catch (Exception error)
        {
            throw new RegistryActionExecutionException(submissionStarted, error);
        }
    }
}

public abstract class RegistrySubmissionRejectedException(string message) : InvalidOperationException(message);

/// <summary>A fresh registry read confirms that the requested deletion was not applied.</summary>
public sealed class RegistryDeletionRefusedException()
    : InvalidOperationException("Registry refused deletion; the lesson remains unchanged.");

public sealed class RegistryActionCancelledException(bool submissionStarted, OperationCanceledException inner)
    : OperationCanceledException("Registry action cancelled.",
        inner,
        inner.CancellationToken)
{
    public bool SubmissionStarted { get; } = submissionStarted;
}

/// <summary>A locally detected invalid lesson form, before any submission attempt.</summary>
public sealed class RegistryFormPreparationException(InvalidOperationException inner)
    : InvalidOperationException("Registry lesson form preparation failed.", inner);
