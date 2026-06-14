namespace DocumentDatabase;

public interface IDocumentDb
{
    public DocumentAccessor EnsureDocument(RequiredDocumentData data);
    public DocumentDb Source { get; }
}

public static class DocumentDbExtensions
{
    extension (IDocumentDb db)
    {
        public DocumentAccessor Get(DocumentId id)
        {
            return db.Source.Get(id);
        }
    }
}

public sealed class UniquePathDocumentDb(DocumentDb _impl) : IDocumentDb
{
    private readonly Dictionary<FilePath, DocumentId> _documentByPath = new();

    public DocumentDb Source => _impl;

    public DocumentAccessor? GetByFilePath(FilePath path)
    {
        if (_documentByPath.TryGetValue(path, out var id))
        {
            var ret = Source.Get(id);
            return ret;
        }
        return null;
    }

    public bool TryAddDocument(RequiredDocumentData data, out DocumentAccessor doc)
    {
        if (_documentByPath.TryGetValue(data.FilePath, out var existingId))
        {
            doc = _impl.Get(existingId);
            return false;
        }

        var ret = _impl.EnsureDocument(data);
        _documentByPath.Add(data.FilePath, ret.Id);
        doc = ret;
        return false;
    }

    public DocumentAccessor GetOrAddDocument(RequiredDocumentData data)
    {
        _ = TryAddDocument(data, out var ret);
        return ret;
    }

    DocumentAccessor IDocumentDb.EnsureDocument(RequiredDocumentData data)
    {
        return GetOrAddDocument(data);
    }
}


