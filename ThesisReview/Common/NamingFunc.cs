using Microsoft.Extensions.DependencyInjection;

namespace ThesisReview.Common;

public delegate string NamingFunc<T>(T context);

public static class NamingFuncDependencyInjectionExtensions
{
    public static void AddNamingFunc<T>(this IServiceCollection collection, NamingFunc<T> func)
        where T : notnull
    {
        collection.AddSingleton<NamingFunc<T>>(func);
    }
}
