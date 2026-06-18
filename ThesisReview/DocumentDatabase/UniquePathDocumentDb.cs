using System.Runtime.InteropServices;

namespace DocumentDatabase;

public interface IDocumentDb
{
    public DocumentAccessor EnsureDocument(RequiredDocumentData data);
    public BasePathAccessor EnsureBasePath(BasePathData basePath);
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
        public BasePathAccessor Get(BasePathId id)
        {
            return db.Source.GetBasePath(id);
        }

        public IEnumerable<DocumentAccessor> GetDocuments()
        {
            return db.Source.GetDocuments();
        }

        public IEnumerable<DocumentAccessor> GetDocuments(BasePathId basePathId)
        {
            foreach (var document in db.Source.GetDocuments())
            {
                if (document.BasePathId == basePathId)
                {
                    yield return document;
                }
            }
        }
    }
}

public sealed class UniquePathDocumentDb(DocumentDb _impl) : IDocumentDb
{
    private readonly Dictionary<DocumentPathKey, DocumentId> _documentByPath = new();
    private readonly Dictionary<BasePath, BasePathId> _basePaths = new();

    public DocumentDb Source => _impl;

    public DocumentAccessor? GetByFilePath(
        BasePathId basePath,
        FilePath path)
    {
        if (_documentByPath.TryGetValue(new(basePath, path), out var id))
        {
            var ret = Source.Get(id);
            return ret;
        }
        return null;
    }

    public bool TryAddDocument(RequiredDocumentData data, out DocumentAccessor doc)
    {
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(
            _documentByPath,
            new(data.BasePath, data.FilePath),
            out var exists);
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

    public BasePathAccessor EnsureBasePath(BasePathData basePath)
    {
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(_basePaths, basePath.BasePath, out var exists);
        var db = Source;
        if (exists)
        {
            var d = db.Get(id);
            if (d.Tag != basePath.Tag)
            {
                throw new ArgumentException("Tag didn't match the existing tag", nameof(basePath));
            }
            return d;
        }
        else
        {
            var ret = Source.EnsureBasePath(basePath);
            id = ret.Id;
            return ret;
        }
    }
}

public readonly record struct DocumentPathKey(
    BasePathId BasePath,
    FilePath FilePath);
