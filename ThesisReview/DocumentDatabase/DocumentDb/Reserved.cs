using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DocumentDatabase;

public partial interface IDocumentEvents
{
    public void DocumentsReserved(int count);
    public void BasePathsReserved(int count);
}

public sealed partial class DocumentDb
{
    private static Reserved<T> Reserve<T, V>(
        List<V> storage, 
        V defaultValue,
        int count)
    {
        var start = storage.Count;
        CollectionsMarshal.SetCount(storage, start + count);
        for (int i = start; i < start + count; i++)
        {
            storage[i] = defaultValue;
        }
        T startWrapped = Unsafe.As<int, T>(ref start);
        return new(startWrapped, count);
    }
    public Reserved<DocumentId> ReserveDocuments(int count)
    {
        return Reserve<DocumentId, DocumentData>(_documents, default, count);
    }
    public Reserved<BasePathId> ReserveBasePaths(int count)
    {
        return Reserve<BasePathId, BasePathData>(_basePaths, BasePathData.Null, count);
    }
}

public readonly struct Reserved<T>
{
    static Reserved()
    {
        if (Marshal.SizeOf<T>() != sizeof(int))
        {
            throw new InvalidOperationException("Must be an int or a wrapped int");
        }
    }

    private readonly T _first;
    private readonly int _count;

    internal Reserved(T first, int count)
    {
        _first = first;
        _count = count;
    }

    public struct Enumerator(Reserved<T> _self)
    {
        private int _offset = -1;

        public bool MoveNext()
        {
            _offset++;
            if (_offset == _self._count)
            {
                return false;
            }
            return true;
        }

        public DocumentId Current
        {
            get
            {
                var c = _self._first;
                var val = Unsafe.As<T, int>(ref c);
                return new(val + _offset);
            }
        }
    }

    public Enumerator GetEnumerator() => new Enumerator(this);
}

