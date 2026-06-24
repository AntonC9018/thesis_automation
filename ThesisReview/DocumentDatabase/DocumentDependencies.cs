namespace DocumentDatabase;

public interface IWriteDocumentDependencies
{
    internal void SetDependency(
        DocumentId dependency,
        DocumentId dependent);
}

public struct DocumentDependencyBuilder(
    DocumentId _id,
    IWriteDocumentDependencies _impl)
{
    public void DependsOn(DocumentId dependency)
    {
        _impl.SetDependency(
            dependency: dependency,
            dependent: _id);
    }
}

public static class WriteDocumentDependenciesExtensions
{
    extension (IWriteDocumentDependencies self)
    {
        public DocumentDependencyBuilder Document(DocumentId id) => new(id, self);
    }
}

public readonly struct DocumentDependencies(HashSet<DocumentId> _set)
{
    public HashSet<DocumentId>.Enumerator GetEnumerator() => _set.GetEnumerator();
}
public readonly struct DocumentDependents(HashSet<DocumentId> _set)
{
    public HashSet<DocumentId>.Enumerator GetEnumerator() => _set.GetEnumerator();
}

public interface IReadDocumentDependencies
{
    public DocumentDependencies GetDependencies(DocumentId document);
    public DocumentDependents GetDependents(DocumentId document);
}

public sealed class DocumentDependenciesService :
    IWriteDocumentDependencies,
    IReadDocumentDependencies
{
    public DocumentDependencies GetDependencies(DocumentId document)
    {
        throw new NotImplementedException();
    }

    public DocumentDependents GetDependents(DocumentId document)
    {
        throw new NotImplementedException();
    }

    public void SetDependency(DocumentId dependency, DocumentId dependent)
    {
        throw new NotImplementedException();
    }
}

