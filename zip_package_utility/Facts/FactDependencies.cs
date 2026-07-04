namespace FactDatabase;

public interface IFactDependencyEvents
{
    public void DependencySet(
        FactId dependent,
        FactId dependency);
}

public interface IWriteFactDependencies
{
    internal void SetDependency(
        FactId dependency,
        FactId dependent);
}

public interface IReadFactDependencies
{
    public FactDependencies GetDependencies(FactId document);
    public FactDependents GetDependents(FactId document);
}

public struct FactDependencyBuilder(
    FactId _id,
    IWriteFactDependencies _impl)
{
    public void DependsOn(FactId dependency)
    {
        _impl.SetDependency(
            dependency: dependency,
            dependent: _id);
    }
}

public static class WriteFactDependenciesExtensions
{
    extension (IWriteFactDependencies self)
    {
        public FactDependencyBuilder Fact(FactId id) => new(id, self);
    }
}

public readonly struct FactDependencies(HashSet<FactId> _set)
{
    public HashSet<FactId>.Enumerator GetEnumerator() => _set.GetEnumerator();
}
public readonly struct FactDependents(HashSet<FactId> _set)
{
    public HashSet<FactId>.Enumerator GetEnumerator() => _set.GetEnumerator();
}

public sealed class FactDependenciesService : IReadFactDependencies
{
    public FactDependencies GetDependencies(FactId document)
    {
        throw new NotImplementedException();
    }

    public FactDependents GetDependents(FactId document)
    {
        throw new NotImplementedException();
    }

    public void SetDependency(FactId dependency, FactId dependent)
    {
        throw new NotImplementedException();
    }
}

