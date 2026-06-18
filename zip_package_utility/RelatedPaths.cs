using System.Runtime.InteropServices;
using DocumentDatabase;

public sealed class RelatedPaths
{
    private readonly Dictionary<BasePathId, HashSet<BasePathId>> _relations = new();

    public BasePathId? GetRelation(BasePathId self)
    {
        if (_relations.TryGetValue(self, out var ret))
        {
            return ret.FirstOrDefault(x => x != self);
        }
        return null;
    }

    public HashSet<BasePathId> GetGroup(BasePathId basePathId)
    {
        ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(
            _relations,
            basePathId,
            out var exists);
        if (!exists)
        {
            group = [basePathId];
        }

        return group!;
    }

    public void Add(BasePathId a, BasePathId b)
    {
        _relations.EnsureCapacity(_relations.Count + 2);
        var groupA = GetGroup(a);
        var groupB = GetGroup(b);
        if (groupA == groupB)
        {
            return;
        }

        foreach (var basePathId in groupB)
        {
            groupA.Add(basePathId);
        }

        foreach (var basePathId in groupA)
        {
            _relations[basePathId] = groupA;
        }
    }
}
