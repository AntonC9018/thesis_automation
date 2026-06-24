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
    public required UniquePathDocumentDb Documents { get; init; }
    public required ThesisWorkbookDomain Uni { get; init; }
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

    public NextFlushUpdateQueue FlushUpdateQueue { get; } = new();

    // TODO: add scope support by pushing a new value here.
    internal List<IDataService> DataServices { get; } = new();
    internal List<DataSnapshot> Snapshots { get; } = new();
    
    // At the start, take snapshot of the db.
    // Then on commit it's going to see what was added or changed and update the db with that.
    // This should somehow consider all services.
    public async ValueTask Flush()
    {
        foreach (var x in DataServices)
        {
            if (x is IBatchFlush flush)
            {
                flush.GetUpdates(this);
            }
        }
        await FlushUpdateQueue.Flush();
    }

    // Data sets are services scoped to this context that have to be considered
    // when committing data to the database.
    public T DataService<T>() where T : class, IDataService
    {
        var ret = ServiceProvider.GetRequiredService<T>();
        return ret;
    }
}

public interface IDataService
{
}

public readonly record struct DataSnapshot(object? Value);

public interface IDataSnapshotProvider
{
    public DataSnapshot GetSnapshot();

    // Should add the updates to context.NextFlushUpdateQueue
    public void GetUpdates(
        TaskExecutionContext context,
        DataSnapshot snapshot);
}

public readonly record struct NextFlushUpdateQueue
{
    public async ValueTask Flush()
    {
        // TODO:
    }
}

public interface IBatchFlush : IDataService
{
    // Should add the updates to context.NextFlushUpdateQueue
    public void GetUpdates(TaskExecutionContext context);
}

public static class DataServiceRegistration
{
    extension (IServiceCollection services)
    {
        private static void AddToContext(IServiceProvider sp, IDataService obj)
        {
            var ctx = sp.GetRequiredService<TaskExecutionContext>();
            ctx.DataServices.Add(obj);
            ctx.Snapshots.Add(new());
        }

#if false
        public void EnableDataServices()
        {
            var marker = typeof(IDataService);
            var count = services.Count;
            for (int i = 0; i < count; i++)
            {
                var service = services[i];
                if (service.ImplementationType is { } implType)
                {
                    if (implType.IsAssignableTo(marker))
                    {
                        if (service.Lifetime != ServiceLifetime.Scoped)
                        {
                            throw new InvalidOperationException(
                                $"Service {implType} must be scoped, because it's a data service!");
                        }
                        Wrap();
                    }
                }
                else
                {
                }

                void Wrap()
                {
                    var fac = service.ImplementationFactory;
                    services[i] = new(
                        serviceType: service.ServiceType,
                        factory: sp =>
                        {
                            object ret;
                            if (fac is not null)
                            {
                                ret = fac(sp);
                            }
                            else
                            {
                                ret = ActivatorUtilities.CreateInstance(sp, implType);
                            }
                            AddToContext(sp, ret);
                            return ret;
                        },
                        lifetime: service.Lifetime);
                }
            }
        }
#endif

        public void AddDataService<T>() where T : class, IDataService
        {
            services.AddScoped<T>(sp =>
            {
                var ret = ActivatorUtilities.CreateInstance<T>(sp);
                AddToContext(sp, ret);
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

