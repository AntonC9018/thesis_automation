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
    public TaskExecutionContext(
        DataSetFactoryRegistry factories,
        IServiceProvider sp)
    {
        ContextContainer = new(sp, factories);
    }

    public required UniquePathDocumentDb Documents { get; init; }
    public required ThesisWorkbookDomain Uni { get; init; }
    public required BaseExecutionContext Base { get; init; }

    // Generally should not be used in favor of DI or regular parameters.
    public IServiceProvider ServiceProvider => ContextContainer;
    private WrappedServiceProvider ContextContainer { get; }

    // If the service is supposed to be making updates in the scope 
    // of the same transaction concurrently,
    // it must lock on this before doing any updates.
    // TODO: Maybe make this a semaphore.
    public object ConcurrencyLock { get; } = new();

    public CancellationToken CancellationToken => Base.CancellationToken;
    public ErrorsAbstraction Errors => Base.Errors;
    public EventsAbstraction Events => Base.Events;
    
    // At the start, take snapshot of the db.
    // Then on commit it's going to see what was added or changed and update the db with that.
    // This should somehow consider all services.
    public Task Flush() => Task.CompletedTask;

    // Get or add the given data set.
    // Data sets are services scoped to this context that have to be considered
    // when committing data to the database.
    public T DataSet<T>() where T : class
    {
        var ret = ContextContainer.GetRequiredSpecialService<T>();
        return ret;
    }
}

public class DataSetFactory(
    Type[] _additionalServiceTypes,
    Type _implementationType)
{
    public virtual object Create(IServiceProvider sp) => 
        ActivatorUtilities.CreateInstance(sp, ImplementationType);
    public Type[] AdditionalServiceTypes { get; } = _additionalServiceTypes;
    public Type ImplementationType { get; } = _implementationType;
}

public sealed class DataSetFactoryRegistry
{
    private Dictionary<Type, DataSetFactory> _typeMap;

    public DataSetFactory? GetFactory(Type type) => _typeMap.GetValueOrDefault(type);

    public DataSetFactoryRegistry(IEnumerable<DataSetFactory> factories)
    {
        _typeMap = new();
        foreach (var f in factories)
        {
            _typeMap.Add(f.ImplementationType, f);
            foreach (var type in f.AdditionalServiceTypes)
            {
                _typeMap.Add(type, f);
            }
        }
    }
}

internal sealed class WrappedServiceProvider(
    // TODO: Proper scope support.
    // This is actually wrong, it should get the current one, because the scopes might nest.
    // We don't want this to reference services from a subscope.
    IServiceProvider _fallback,
    DataSetFactoryRegistry _factories) 

    : IServiceProvider, IAsyncDisposable
{
    private readonly Dictionary<Type, object> _services = new();

    public T GetRequiredSpecialService<T>()
        where T : class
    {
        var ret = GetSpecialService(typeof(T));
        if (ret == null)
        {
            throw new InvalidOperationException($"Service of type {typeof(T)} not found!");
        }
        return (T) ret;
    }

    public object? GetSpecialService(Type serviceType)
    {
        var factory = _factories.GetFactory(serviceType);
        if (factory == null)
        {
            return null;
        }
        var implType = factory.ImplementationType;
        if (_services.TryGetValue(implType, out var service))
        {
            return service;
        }
        service = factory.Create(this);
        _services[implType] = service;
        return service;
    }

    public object? GetService(Type serviceType)
    {
        if (GetSpecialService(serviceType) is { } special)
        {
            return special;
        }

        var ret = _fallback.GetRequiredService(serviceType);
        return ret;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var service in _services)
        {
            if (service.Value is IAsyncDisposable ad)
            {
                await ad.DisposeAsync();
            }
            else if (service.Value is IDisposable d)
            {
                d.Dispose();
            }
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

