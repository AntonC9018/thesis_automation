using DocumentDatabase;

public sealed class RelatedPaths
{
    private readonly Dictionary<BasePathId, HashSet<BasePathId>> _relations = new();

    public BasePathId? GetRelation(BasePathId self)
    {
        if (_relations.TryGetValue(self, out var group))
        {
            foreach (var relatedPath in group)
            {
                if (relatedPath != self)
                {
                    return relatedPath;
                }
            }
        }

        return null;
    }

    public HashSet<BasePathId> GetGroup(BasePathId basePathId)
    {
        if (!_relations.TryGetValue(basePathId, out var group))
        {
            group = [basePathId];
            _relations.Add(basePathId, group);
        }

        return group;
    }

    public void Add(BasePathId a, BasePathId b)
    {
        _relations.EnsureCapacity(_relations.Count + 2);
        var groupA = GetGroup(a);
        var groupB = GetGroup(b);
        groupA.Add(b);
        groupB.Add(a);
    }
}
