namespace DocumentDatabase;

public interface IDirtyEvents
{
    public void DocumentSetDirty(DocumentId id, bool value);
}

public readonly struct DirtyDocuments(HashSet<DocumentId> _dirty)
{
    public IReadOnlySet<DocumentId> Value => _dirty;
}

public sealed class DirtyDocumentsDb(
    IDirtyEvents _events) 
    : IDataService
{
    private HashSet<DocumentId> _dirty = new();

    /// <summary>
    /// Returns true if the dirtiness changed.
    /// </summary>
    public bool SetDirty(DocumentId id, bool value = true)
    {
        if (Impl())
        {
            _events.DocumentSetDirty(id);
            return true;
        }
        return false;

        bool Impl()
        {
            if (value)
            {
                return _dirty.Add(id);
            }
            else
            {
                return _dirty.Remove(id);
            }
        }
    }
    public bool GetDirty(DocumentId id)
    {
        return _dirty.Contains(id);
    }
    public DirtyDocuments DirtyDocuments => new(_dirty);
}
