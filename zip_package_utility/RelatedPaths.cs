using System.Runtime.InteropServices;
using DocumentDatabase;

sealed class RelatedPaths(IDocumentDb db)
{
    private readonly Dictionary<BasePathId, BasePathId> _relations = new();

    public BasePathId? GetRelation(BasePathId self)
    {
        if (_relations.TryGetValue(self, out var ret))
        {
            return ret;
        }
        return null;
    }

    public void Add(BasePathId a, BasePathId b)
    {
        _relations.EnsureCapacity(_relations.Count + 2);
        ref var seta = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, a, out bool existsa);
        ref var setb = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, b, out bool existsb);

        if (existsa || existsb)
        {
            var source = db.Source;
            var apath = source.GetBasePath(a);
            var bpath = source.GetBasePath(b);
            throw new NotSupportedException($"Make sure only one relation is in place. Paths '{apath}' and '{bpath}'");
        }
        seta = b;
        setb = a;
    }
}

