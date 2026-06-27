using System.Collections.Concurrent;
using Common;
using DocumentDatabase;
using Microsoft.Extensions.DependencyInjection;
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
    public required BaseExecutionContext Base { get; init; }

    // Generally should not be used in favor of DI or regular parameters.
    public required IServiceProvider ServiceProvider { get; init; }

    // If the service is supposed to be making updates in the scope 
    // of the same transaction concurrently,
    // it must lock on this before doing any updates.
    // TODO: Maybe make this a semaphore.
    public object ConcurrencyLock { get; } = new();

    public CancellationToken CancellationToken => Base.CancellationToken;
    public ErrorsAbstraction Errors => Base.Errors;
    public EventsAbstraction Events => Base.Events;
}

public static class TaskExecutionContextExtensions
{
    extension (TaskExecutionContext self)
    {
        public UniquePathDocumentDb Documents => self.ServiceProvider.GetRequiredService<UniquePathDocumentDb>();
        public ThesisWorkbookDomain Uni => self.ServiceProvider.GetRequiredService<ThesisWorkbookDomain>();
    }
}

public readonly record struct NextFlushUpdateQueue
{
    public async ValueTask Flush()
    {
        // TODO:
    }
}

public interface IBatchFlush : IPersistenceWriter
{
    // Should add the updates to context.NextFlushUpdateQueue
    public void GetUpdates(TaskExecutionContext context);
}

public interface IPersistenceWriter
{
}

public interface IPersistenceQueue
{
    public bool Accept(
        TaskExecutionContext context,
        IPersistenceReader reader);
    public ValueTask Flush(
        TaskExecutionContext context);
}

public sealed class PersistenceHandlersTracker
{
    // TODO: add scope support by pushing a new value here.
    internal List<IPersistenceWriter> DataServices { get; } = new();
}


public static class DataServiceRegistration
{
    extension (IServiceCollection services)
    {
        private static void Track(IServiceProvider sp, IPersistenceWriter obj)
        {
            var ctx = sp.GetRequiredService<PersistenceHandlersTracker>();
            ctx.DataServices.Add(obj);
        }

        public void AddPersistenceHandler<T>() where T : class, IPersistenceWriter
        {
            services.AddScoped(sp =>
            {
                var ret = ActivatorUtilities.CreateInstance<T>(sp);
                Track(sp, ret);
                return ret;
            });
        }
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

