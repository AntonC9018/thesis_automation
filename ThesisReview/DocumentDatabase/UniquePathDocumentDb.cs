using System.Runtime.InteropServices;

namespace DocumentDatabase;

public interface IDocumentDb
{
    public DocumentAccessor EnsureDocument(RequiredDocumentData data);
    public BasePathId EnsureBasePath(BasePath basePath);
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
        public BasePath Get(BasePathId id)
        {
            return db.Source.GetBasePath(id);
        }
    }
}

public sealed class UniquePathDocumentDb(DocumentDb _impl) : IDocumentDb
{
    private readonly Dictionary<FilePath, DocumentId> _documentByPath = new();
    private readonly Dictionary<BasePath, BasePathId> _basePaths = new();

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
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(_documentByPath, data.FilePath, out var exists);
        if (exists)
        {
            doc = _impl.Get(id);
            return false;
        }

        var ret = _impl.EnsureDocument(data);
        id = ret.Id;
        doc = ret;
        return true;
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

    public BasePathId EnsureBasePath(BasePath basePath)
    {
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(_basePaths, basePath, out var exists);
        if (!exists)
        {
            id = Source.EnsureBasePath(basePath);
        }
        return id;
    }
}

