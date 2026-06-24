using System.Collections.ObjectModel;

namespace DocumentDatabase;

public readonly struct DirtyDocuments(HashSet<DocumentId> _dirty)
{
    public IReadOnlySet<DocumentId> Value => _dirty;
}

public sealed class DirtyDocumentsDb
{
    private HashSet<DocumentId> _dirty = new();

    public bool SetDirty(DocumentId id)
    {
        return _dirty.Add(id);
    }
    public bool GetDirty(DocumentId id)
    {
        return _dirty.Contains(id);
    }
    public DirtyDocuments DirtyDocuments => new(_dirty);
}
