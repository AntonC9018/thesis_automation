using System.Diagnostics.CodeAnalysis;
using CommandDotNet.Builders;
using Microsoft.Extensions.DependencyInjection;

namespace ThesisReview.Cli;

public sealed class CliDependencyResolver(IServiceProvider _rootSp) 
    : IDependencyResolver, IServiceProvider
{
    private AsyncLocal<IServiceProvider?> _sp = new();
    private IServiceProvider Sp => _sp.Value ?? _rootSp;

    public object? Resolve(Type type)
    {
        return Sp.GetRequiredService(type);
    }

    public bool TryResolve(Type type, [NotNullWhen(true)] out object? item)
    {
        item = Sp.GetService(type);
        return item != null;
    }

    public Scope BeginScope()
    {
        var scope = Sp.CreateAsyncScope();
        var prev = _sp.Value;
        _sp.Value = scope.ServiceProvider;
        return new(this, scope, prev);
    }

    public object? GetService(Type serviceType)
    {
        return Sp.GetService(serviceType);
    }

    public readonly struct Scope(
        CliDependencyResolver _self,
        AsyncServiceScope _scope,
        IServiceProvider? _previous): IAsyncDisposable
    {
        public IServiceProvider ServiceProvider => _scope.ServiceProvider;

        public ValueTask DisposeAsync()
        {
            var current = _self._sp.Value;
            if (current != ServiceProvider)
            {
                throw new InvalidOperationException("Some scope was not disposed!");
            }
            _self._sp.Value = _previous;
            return _scope.DisposeAsync();
        }
    }
}

