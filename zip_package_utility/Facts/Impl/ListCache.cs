using System.Diagnostics;
using ScheduleLib.Helper.Helper;

namespace FactDatabase;

internal sealed class ListCache<T>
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

internal readonly struct ListCacheScope<T>(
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

