using System.Collections.Concurrent;
using Common;
using DocumentDatabase;
using Microsoft.Extensions.Options;
using ThesisReview;

public sealed class BaseExecutionContext
{
    public required CancellationToken CancellationToken { get; init; }
    public required ErrorsAbstraction Errors { get; init; }
    public required EventsAbstraction Events { get; init; }
}

// TODO: 
// Gather more evidence and think about these 2 abstractions.
// Maybe there is a good way to unite them / use the same building blocks for them.
public readonly record struct EventsAbstraction : IExecutionEvents
{
    // Logs are pushed to here.
    public required IExecutionEvents Adder { get; init; }

    // Logs that are stored are read from here.
    public required IEventHistory History { get; init; }

    // Hoping this is inlined, otherwise a lot of boxing will happen.
    public void Add<T>(ExecutionEventKey<T> key, T payload)
        where T : notnull
    {
        Adder.Add(key, payload);
    }
}

public readonly record struct ErrorsAbstraction
{
    // Errors are pushed to here while executing.
    // Should not be used for just adding errors.
    public required ErrorSink UnderlyingErrorSink { get; init; }

    // Exists to decide the severity / drop errors / remap errors.
    // Maybe implement settings scoper per function.
    public required ErrorAdder Adder { get; init; }

    public void Add<TError>(TError error)
        where TError : notnull
    {
        Adder.Add(UnderlyingErrorSink, error);
    }
}

public sealed class TaskExecutionContext
{
    public required UniquePathDocumentDb Documents { get; init; }
    public required ThesisWorkbookDomain Uni { get; init; }
    public required BaseExecutionContext Base { get; init; }

    // Generally should not be used in favor of DI or regular parameters.
    public required IServiceProvider ServiceProvider { get; init; }

    public CancellationToken CancellationToken => Base.CancellationToken;
    public ErrorsAbstraction Errors => Base.Errors;
    public EventsAbstraction Events => Base.Events;
    
    // At the start, take snapshot of the db.
    // Then on commit it's going to see what was added or changed and update the db with that.
    // This should somehow consider all services.
    public Task Flush() => Task.CompletedTask;

    // Get or add the given data set.
    public T DataSet<T>()
    {
    }
}

public interface IErrorAdder
{
    public void Add<TError>(ErrorSink errorSink, TError error)
        where TError : notnull;
}

public sealed class ErrorSettings
{
    public HashSet<Type> NonCritical { get; set; } = new();
    public HashSet<Type> Ignored { get; set; } = new();
}

public sealed class ErrorAdder(IOptions<ErrorSettings> opts) : IErrorAdder
{
    private readonly ErrorSettings _settings = opts.Value;

    public void Add<TError>(ErrorSink errorSink, TError error) where TError : notnull
    {
        if (_settings.NonCritical.Contains(typeof(TError)))
        {
            errorSink.Add(Severity.Warning, error);
        }
        if (_settings.Ignored.Contains(typeof(TError)))
        {
            return;
        }
        else
        {
            errorSink.Add(Severity.Error, error);
        }
    }
}

public readonly record struct ExecutionEventKey(string Value)
{
}

public readonly record struct NoPayload
{
}

public readonly record struct ExecutionEventKey<T>(ExecutionEventKey Value)
{
    public ExecutionEventKey(string value) 
        : this(new ExecutionEventKey(value))
    {
    }

    public static implicit operator ExecutionEventKey(ExecutionEventKey<T> self) => self.Value;
}

public readonly record struct ExecutionEventPayload(object? Value)
{
}

public readonly record struct ExecutionEvent(
    ExecutionEventKey Key,
    DateTimeOffset Timestamp,
    ExecutionEventPayload Data)
{
}

public interface IExecutionEvents
{
    public void Add<T>(ExecutionEventKey<T> key, T payload)
        where T : notnull;
}

public interface IEventHistory
{
    public IEnumerable<ExecutionEvent> History { get; }
}

public static class ExecutionEventsExtensions
{
    extension (IExecutionEvents self)
    {
        public void Add(ExecutionEventKey<NoPayload> key)
        {
            self.Add(key, new());
        }
    }
}

// public sealed class ExecutionEventsComposer(
//     IEnumerable<IExecutionEvents> handlers) : IExecutionEvents
// {
// }

public sealed class ExecutionEventsHistory(TimeProvider time) 
    : IExecutionEvents, IEventHistory
{
    private readonly ConcurrentBag<ExecutionEvent> _history = new();

    public void Add<T>(ExecutionEventKey<T> key, T payload)
        where T : notnull
    {
        _history.Add(new(key, time.GetUtcNow(), new(payload)));
    }

    public IEnumerable<ExecutionEvent> History
    {
        get
        {
            return _history;
        }
    }
}

