using System.Collections;
using System.Diagnostics;
using ScheduleLib.Helper.Helper;

namespace FactDatabase;

public interface IFactDependencyHasher<T>
{
    public Hash GetHash(FactRef<T> fact, FactDb db);
}

public interface IFactDependencyResolver<T>
{
    public void Resolve(FactRef<T> fact, List<FactId> output);
}

public sealed class ListCache<T>
{
    private List<T>? _list = new();

    public ListCacheScope<T> Get()
    {
        // TODO: Proper impl
        Debug.Assert(_list != null);
        Debug.Assert(_list.IsEmpty);
        return new(this, _list);
    }

    internal void Return(List<T> val)
    {
        Debug.Assert(_list is null);
        val.Clear();
        _list = val;
    }
}

public readonly struct ListCacheScope<T>(
    ListCache<T> _cache,
    List<T> _list) 

    : IDisposable
{
    public List<T> Value => _list;
    public void Dispose()
    {
        _cache.Return(_list);
    }
}

// The default
public sealed class FullHasher<T>(
    IFactDependencyResolver<T> _depResolver,
    ListCache<FactId> _listCache) 

    : IFactDependencyHasher<T>
{
    public Hash GetHash(
        in Fact<T> fact,
        FactDb db)
    {
        using var list = _listCache.Get();
        _depResolver.Get(fact, list.Value);
        var hasher = new HashCode();
        foreach (var dep in list.Value)
        {
            var h = db.Get(dep).CommonData.FullContentHash;
            hasher.Add(h);
        }
        return new(hasher);
    }
}

public sealed class FactDbModel
{
    public IFactDependencyHasher<T> GetHasher<T>() => throw new NotImplementedException();
    public IEnumerable<FactId> GetNewFacts() => throw new NotImplementedException();
    public SelectionDefinitionCollection GetProvidedSelections(IEnumerable<Type> types) 
        => throw new NotImplementedException();
    public ISelectorDefinition GetSelector(SelectionDefinition selection) => throw new NotImplementedException();
}

public interface ISelectorDefinition
{
}

public sealed class SelectionDefinitionCollection : IReadOnlyList<SelectionDefinition>
{
    public SelectionDefinition this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionDefinition> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionDefinition
{
    public IEnumerable<Type> ProviderTypes => throw new NotImplementedException();
    public SelectionConsumerTypeCollection ConsumerTypes => throw new NotImplementedException();

    internal Lookup CreateLookup()
    {
        throw new NotImplementedException();
    }
}

public sealed class Lookup
{
}

public sealed class SelectionProviderTypes : IReadOnlyList<SelectionProviderType>
{
    public SelectionProviderType this[int index] => throw new NotImplementedException();

    public int Count => throw new NotImplementedException();

    public IEnumerator<SelectionProviderType> GetEnumerator()
    {
        throw new NotImplementedException();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}

public sealed class SelectionConsumerTypeCollection : IReadOnlyList<SelectionConsumerType>
{
    public SelectionConsumerType this[int index] => throw new NotImplementedException();

    public int Count => throw new NotImplementedException();

    public IEnumerator<SelectionConsumerType> GetEnumerator()
    {
        throw new NotImplementedException();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}

public sealed class SelectionProviderType
{
}

public sealed class SelectionConsumerType
{
    internal ISelectorDefinition GetKeySelector(SelectionDefinition selection)
    {
        throw new NotImplementedException();
    }
}

