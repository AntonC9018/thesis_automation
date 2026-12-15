using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Anton.LayeredData.Retrieval;
using Microsoft.Extensions.DependencyInjection;
using Anton.Utilities.DependencyInjection;

namespace Anton.LayeredData;

public static class RegistrationHelper
{
    public static void AddLayeredData(this IServiceCollection services)
    {
        services.AddSingleton<TreeBuilder>();
        services.AddScoped<DataProvider>();
        services.AddOptions<OpenHierarchyOptions>();

        services.AddSingleton<TreeSerializer>();
        services.AddOptions<JsonSerializerOptions>(TreeSerializer.ServiceKey)
            .Configure(opts =>
            {
                _ = opts;
            });
        services.ConfigureOptions<ConfigureSerializationOptions>();
    }

    public static void RegisterBasicOperationsAndMergers<T>(this IServiceCollection services)
        where T : class
    {
        RegisterBasicOperationsAndMergersForType(services, typeof(T));
    }

    public static void RegisterBasicOperationsAndMergersForType(
        IServiceCollection services,
        Type type)
    {
        if (!ProcessSelf_CheckShouldProcessChildren())
        {
            return;
        }
        ProcessChildren();
        return;

        bool ProcessSelf_CheckShouldProcessChildren()
        {
            bool RequiresImmutableOperations()
            {
                if (type == typeof(string))
                {
                    return true;
                }

                if (type == typeof(Type))
                {
                    return true;
                }

                if (type.IsInterface)
                {
                    return true;
                }

                if (type.IsSubclassOf(typeof(Delegate)))
                {
                    return true;
                }

                return false;
            }

            if (RequiresImmutableOperations())
            {
                var serviceType = typeof(IBasicOperations<>).MakeGenericType(type);
                var implType = typeof(ImmutableClassBasicOperations<>).MakeGenericType(type);
                services.TryAddSingleton(service: serviceType, implementationType: implType);
                return false;
            }

            // TODO: also check base types
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                var elementType = type.GetGenericArguments()[0];
                var listType = typeof(List<>).MakeGenericType(elementType);
                Debug.Assert(listType == type);
                {
                    var serviceType = typeof(IMerger<>).MakeGenericType(type);
                    var implType = typeof(ListMerger<>).MakeGenericType(elementType);
                    services.TryAddSingleton(service: serviceType, implementationType: implType);
                }
                {
                    var serviceType = typeof(IBasicOperations<>).MakeGenericType(type);
                    var implType = typeof(ListBasicOperations<>).MakeGenericType(elementType);
                    services.TryAddSingleton(service: serviceType, implementationType: implType);
                }
                RegisterBasicOperationsAndMergersForType(services, elementType);
                return false;
            }

            if (type.IsClass)
            {
                bool added = false;
                {
                    var serviceType = typeof(IBasicOperations<>).MakeGenericType(type);
                    var implType = typeof(ReflectionBasicOperations<>).MakeGenericType(type);
                    if (services.TryAddSingleton(service: serviceType, implementationType: implType))
                    {
                        added = true;
                    }
                }
                {
                    var serviceType = typeof(IMerger<>).MakeGenericType(type);
                    var implType = typeof(ReflectionMerger<>).MakeGenericType(type);
                    if (services.TryAddSingleton(service: serviceType, implementationType: implType))
                    {
                        added = true;
                    }
                }
                return added;
            }

            if (Nullable.GetUnderlyingType(type) is { } underlyingType)
            {
                var serviceType = typeof(IBasicOperations<>).MakeGenericType(type);
                var implType = typeof(NullableStructBasicOperations<>).MakeGenericType(underlyingType);
                services.TryAddSingleton(service: serviceType, implementationType: implType);
                return false;
            }

            {
                var serviceType = typeof(IBasicOperations<>).MakeGenericType(type);
                var implType = typeof(ImmutableStructBasicOperations<>).MakeGenericType(type);
                services.TryAddSingleton(service: serviceType, implementationType: implType);
            }
            return false;
        }

        void ProcessChildren()
        {
            var properties = type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
            var members = properties.AsEnumerable<MemberInfo>()
                .Concat(fields);
            foreach (var m in members)
            {
                Type mtype;
                if (m is PropertyInfo p)
                {
                    mtype = p.PropertyType;
                }
                else if (m is FieldInfo f)
                {
                    mtype = f.FieldType;
                }
                else
                {
                    throw Unreachable();
                }

                RegisterBasicOperationsAndMergersForType(services, mtype);
            }
        }
    }

    internal static bool TryAddSingleton(
        this IServiceCollection collection,
        Type service,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        Type implementationType)
    {
        ArgumentNullException.ThrowIfNull(collection, nameof(collection));
        ArgumentNullException.ThrowIfNull(service, nameof(service));
        ArgumentNullException.ThrowIfNull(implementationType, nameof(implementationType));
        var descriptor = ServiceDescriptor.Singleton(service: service, implementationType: implementationType);
        return collection.TryAdd(descriptor);
    }

    internal static bool TryAddScoped(
        this IServiceCollection collection,
        Type service,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        Type implementationType)
    {
        ArgumentNullException.ThrowIfNull(collection, nameof(collection));
        ArgumentNullException.ThrowIfNull(service, nameof(service));
        ArgumentNullException.ThrowIfNull(implementationType, nameof(implementationType));
        var descriptor = ServiceDescriptor.Scoped(service: service, implementationType: implementationType);
        return collection.TryAdd(descriptor);
    }

    private static bool TryAdd(this IServiceCollection collection, ServiceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(collection, nameof(collection));
        ArgumentNullException.ThrowIfNull(descriptor, nameof(descriptor));
        int count = collection.Count;
        for (int index = 0; index < count; ++index)
        {
            if (collection[index].ServiceType == descriptor.ServiceType
                && Equals(objA: collection[index].ServiceKey, objB: descriptor.ServiceKey))
            {
                return false;
            }
        }
        collection.Add(descriptor);
        return true;
    }

    public static void AddMapper<T>(this IServiceCollection collection)
        where T : class, IDataMapperBase
    {
        collection.AddSingleton<IDataMapperBase, T>();
    }

    public static void AddMerger<T>(this IServiceCollection collection)
        where T : IMergerBase
    {
        collection.RegisterRequiredImplementationsOfGenericService<T>(
            markerServiceType: typeof(IMergerBase),
            unboundServiceType: typeof(IMerger<>),
            ServiceLifetime.Singleton);
    }

    public static void AddBasicOperations<T>(this IServiceCollection collection)
        where T : IBasicOperationsBase
    {
        collection.RegisterRequiredImplementationsOfGenericService<T>(
            markerServiceType: typeof(IBasicOperationsBase),
            unboundServiceType: typeof(IBasicOperations<>),
            ServiceLifetime.Singleton);
    }
}
