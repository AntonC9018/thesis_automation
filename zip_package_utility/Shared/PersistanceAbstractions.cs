using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Anton.Utilities.DependencyInjection;

namespace DocumentDatabase.Persistence.Abstractions;

public interface IPersistenceWriter
{
}

public interface IPersistenceReader
{
}

public interface IPersistenceQueue
{
    public bool Accept(
        TaskExecutionContext context,
        IPersistenceReader reader);
    public void Reset();
    public ValueTask Flush(
        TaskExecutionContext context);
}

public sealed class PersistenceHandlersTracker
{
    // TODO: add scope support by pushing a new value here.
    internal List<IPersistenceReader> DataReaders { get; } = new();
}

public sealed class PersistanceQueueRunner(
    IPersistenceQueue _queue,
    PersistenceHandlersTracker _tracker)
{
    public async ValueTask<bool> Flush(
        TaskExecutionContext context)
    {
        foreach (var x in _tracker.DataReaders)
        {
            if (!_queue.Accept(context, x))
            {
                _queue.Reset();
                return false;
            }
        }
        await _queue.Flush(context);
        return true;
    }
}

public static class DataServiceRegistration
{
    extension (IServiceCollection services)
    {
        private static void Track(IServiceProvider sp, IPersistenceReader obj)
        {
            var ctx = sp.GetRequiredService<PersistenceHandlersTracker>();
            ctx.DataReaders.Add(obj);
        }

        public void AddPersistenceReader<T>() where T : class, IPersistenceReader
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

public interface IRunWriterHandlerBase
{
}

public interface IRunWriterHandler<T> : IRunWriter<T>, IRunWriterHandlerBase
{
}

public interface IRunWriterBase
{
}

public interface IRunWriter<T> : IPersistenceWriter, IRunWriterBase
{
    public void WriteRunResult(TaskExecutionContext context, T result);
}

public sealed class AggregatedRunWriter<T>(
    IEnumerable<IRunWriterHandler<T>> handlers) : IRunWriter<T>
{
    private readonly IRunWriterHandler<T>[] _handlers = handlers.ToArray();

    public void WriteRunResult(TaskExecutionContext context, T result)
    {
        foreach (var h in _handlers)
        {
            h.WriteRunResult(context, result);
        }
    }
}

public static class RunExtensions
{
    extension (TaskExecutionContext context)
    {
        public void RegisterRunResult<T>(T result)
        {
            var writer = context.ServiceProvider.GetRequiredService<IRunWriter<T>>();
            writer.WriteRunResult(context, result);
        }
    }

    extension (IServiceCollection services)
    {
        public void AddRunHandler<T>() 
            where T : class, IRunWriterHandlerBase
        {
            services.RegisterRequiredImplementationsOfGenericService<T>(
                typeof(IRunWriterHandlerBase),
                typeof(IRunWriterHandler<>),
                ServiceLifetime.Transient);

            var implementedServices = typeof(T)
                .GetImplementationsOfGenericType(typeof(IRunWriterHandler<>));
            foreach (var x in implementedServices)
            {
                var arg = x.GetGenericArguments()[0];
                var d = new ServiceDescriptor(
                    typeof(IRunWriter<>).MakeGenericType(arg),
                    typeof(AggregatedRunWriter<>).MakeGenericType(arg),
                    ServiceLifetime.Scoped);
                services.TryAdd(d);
            }
        }
    }
}



