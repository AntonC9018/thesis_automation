using DocumentDatabase;
using System.Runtime.InteropServices;

namespace ThesisReview.Common;

public sealed class RelatedDocuments(IDocumentDb db)
{
    private readonly Dictionary<DocumentId, HashSet<DocumentId>> _relations = new();
    public IDocumentDb Source => db;

    public OptionalDocumentId Get(
        DocumentId docId, 
        DocumentFormat format)
    {
        if (!_relations.TryGetValue(docId, out var list))
        {
            return OptionalDocumentId.Null;
        }
        return FindInList(list, format);
    }

    private OptionalDocumentId FindInList(
        HashSet<DocumentId> list,
        DocumentFormat format)
    {
        var source = db.Source;
        foreach (var x in list)
        {
            if (source.Get(x).Format == format)
            {
                return x;
            }
        }
        return OptionalDocumentId.Null;
    }

    public DocumentId GetOrCreateTemp(
        DocumentId docId,
        DocumentFormat format)
    {
        ref var related = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, docId, out bool exists);

        if (!exists)
        {
            related = [docId];
        }
        else
        {
            var optId = FindInList(related!, format);
            if (optId.TryGetValue(out var id))
            {
                return id;
            }
        }

        var tempName = Path.GetTempFileName();
        var tempDoc = db.EnsureDocument(new()
        {
            DocumentFormat = format,
            FilePath = new(tempName),
        });
        related!.Add(tempDoc.Id);
        return tempDoc.Id;
    }
}

