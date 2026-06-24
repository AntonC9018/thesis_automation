using System.Diagnostics.CodeAnalysis;
using CommandDotNet.Builders;
using Microsoft.Extensions.DependencyInjection;

namespace ThesisReview.Cli;

public sealed class CliDependencyResolver(IServiceProvider _rootSp) 
    : IDependencyResolver, IServiceProvider
{
    private AsyncLocal<IServiceProvider?> _scopedServiceProvider = new();
    private IServiceProvider ServiceProvider => _scopedServiceProvider.Value ?? _rootSp;

    public object? Resolve(Type type)
    {
        return ServiceProvider.GetRequiredService(type);
    }

    public bool TryResolve(Type type, [NotNullWhen(true)] out object? item)
    {
        item = ServiceProvider.GetService(type);
        return item != null;
    }

    public Scope BeginScope()
    {
        var scope = ServiceProvider.CreateAsyncScope();
        var prev = _scopedServiceProvider.Value;
        _scopedServiceProvider.Value = scope.ServiceProvider;
        return new(this, scope, prev);
    }

    public object? GetService(Type serviceType)
    {
        return ServiceProvider.GetService(serviceType);
    }

    public readonly struct Scope(
        CliDependencyResolver _self,
        AsyncServiceScope _scope,
        IServiceProvider? _previous): IAsyncDisposable
    {
        public IServiceProvider ServiceProvider => _scope.ServiceProvider;

        public ValueTask DisposeAsync()
        {
            var current = _self._scopedServiceProvider.Value;
            if (current != ServiceProvider)
            {
                throw new InvalidOperationException("Some scope was not disposed!");
            }
            _self._scopedServiceProvider.Value = _previous;
            return _scope.DisposeAsync();
        }
    }
}

