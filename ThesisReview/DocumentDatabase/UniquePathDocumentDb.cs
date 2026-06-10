namespace DocumentDatabase;

public sealed class UniquePathDocumentDb(DocumentDb _impl)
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

    public DocumentAccessor AddDocument(RequiredDocumentData data)
    {
        if (_documentByPath.TryGetValue(data.FilePath, out var existingId))
        {
            return _impl.Get(existingId);
        }

        var ret = _impl.AddDocument(data);
        _documentByPath.Add(data.FilePath, ret.Id);
        return ret;
    }
}


