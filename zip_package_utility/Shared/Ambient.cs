using Microsoft.Extensions.DependencyInjection;

namespace Common;

public sealed class Ambient<T>
    where T : notnull
{
    public T? Value { get; set; }
    public T RequireValue() => Value 
        ?? throw new InvalidOperationException("Must manually initialize ambient value before resolving");
}

public static class AmbientExtensions
{
    extension (IServiceCollection services)
    {
        public void AddAmbientSingleton<T>()
            where T : class
        {
            services.AddAmbient<T>(ServiceLifetime.Singleton);
        }

        public void AddAmbient<T>(ServiceLifetime lifetime)
            where T : class
        {
            services.Add(new ServiceDescriptor(
                serviceType: typeof(Ambient<T>), 
                implementationType: typeof(Ambient<T>),
                lifetime: lifetime));
            services.Add(new ServiceDescriptor(
                serviceType: typeof(T), 
                factory: sp => sp.GetRequiredService<Ambient<T>>().RequireValue(),
                lifetime: lifetime));
        }
    }

    public static void SetAmbient<T>(this IServiceProvider sp, T value)
        where T : class
    {
        sp.GetRequiredService<Ambient<T>>().Value = value;
    }
}

