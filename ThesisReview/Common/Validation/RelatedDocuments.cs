using DocumentDatabase;
using System.Runtime.InteropServices;

namespace ThesisReview.Common;

public sealed class RelatedDocuments(IDocumentDb db)
{
    private readonly Dictionary<DocumentId, HashSet<DocumentId>> _relations = new();
    public IDocumentDb Source => db;

    public void Add(DocumentId a, DocumentId b)
    {
        _relations.EnsureCapacity(_relations.Count + 2);
        ref var seta = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, a, out bool existsa);
        ref var setb = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, b, out bool existsb);
        HashSet<DocumentId> set;
        if (!existsa && !existsb)
        {
            set = [a, b];
        }
        else if (existsa)
        {
            set = seta!;
            set.Add(b);
        }
        else
        {
            set = setb!;
            set.Add(a);
        }

        if (!existsa)
        {
            seta = set;
        }
        if (!existsb)
        {
            setb = set;
        }
    }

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

        // Link to the same set.
        _relations.Add(tempDoc.Id, related);

        return tempDoc.Id;
    }
}

