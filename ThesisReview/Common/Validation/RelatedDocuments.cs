using DocumentDatabase;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace ThesisReview.Common;

public sealed class RelatedDocuments(IDocumentDb db)
{
    private readonly record struct Set(DocumentGroupId GroupId, HashSet<DocumentId> Docs);
    private readonly Dictionary<DocumentId, Set> _relations = new();
    public IDocumentDb Source => db;

    private int _groupId;
    private DocumentGroupId NextGroupId()
    {
        var ret = new DocumentGroupId(_groupId);
        _groupId++;
        return ret;
    }

    public DocumentGroupKey GroupKey(DocumentId documentId)
    {
        var gid = _relations.GetValueOrDefault(documentId).GroupId;
        return new(documentId, gid);
    }

    public HashSet<DocumentId> GetGroup(DocumentId documentId)
    {
        return GetOrCreateSet(documentId).Docs;
    }

    public void Add(DocumentId a, DocumentId b)
    {
        _relations.EnsureCapacity(_relations.Count + 2);
        var existsA = _relations.TryGetValue(a, out var setA);
        var existsB = _relations.TryGetValue(b, out var setB);

        if (!existsA && !existsB)
        {
            var set = new Set(NextGroupId(), [a, b]);
            _relations.Add(a, set);
            _relations.Add(b, set);
            return;
        }

        if (existsA && !existsB)
        {
            setA.Docs.Add(b);
            _relations.Add(b, setA);
            return;
        }

        if (!existsA)
        {
            setB.Docs.Add(a);
            _relations.Add(a, setB);
            return;
        }

        if (setA.Docs == setB.Docs)
        {
            return;
        }

        foreach (var documentId in setB.Docs)
        {
            setA.Docs.Add(documentId);
        }

        foreach (var documentId in setA.Docs)
        {
            _relations[documentId] = setA;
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
        return FindInList(list.Docs, format);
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
            related = new(NextGroupId(), [docId]);
        }
        else
        {
            var optId = FindInList(related.Docs, format);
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
        related.Docs.Add(tempDoc.Id);

        // Link to the same set.
        _relations.Add(tempDoc.Id, related);

        return tempDoc.Id;
    }

    private Set GetOrCreateSet(DocumentId documentId)
    {
        ref var related = ref CollectionsMarshal.GetValueRefOrAddDefault(
            _relations,
            documentId,
            out bool exists);
        if (!exists)
        {
            related = new(NextGroupId(), [documentId]);
        }

        return related;
    }
}

public static class RelatedDocumentsExtensions
{
    extension (RelatedDocuments relatedDocuments)
    {
        public IEnumerable<DocumentId> FindImages(DocumentId documentId)
        {
            return relatedDocuments
                .GetGroup(documentId)
                .OrderBy(x => x.Value)
                .Where(x => relatedDocuments.Source.Get(x).Format == DocumentFormat.Png);
        }

        public OptionalDocumentId FindScannedSourcePdf(DocumentId documentId)
        {
            return FindPdfWithBasePathTagCore(
                relatedDocuments,
                documentId,
                BasePathTag.ScannedPdf);
        }

        public OptionalDocumentId FindOriginalThesisPdf(DocumentId documentId)
        {
            return FindPdfWithBasePathTagCore(
                relatedDocuments,
                documentId,
                BasePathTag.ThesisPdf);
        }

        public OptionalDocumentId FindPdfWithBasePathTag(
            DocumentId documentId,
            BasePathTag basePathTag)
        {
            return FindPdfWithBasePathTagCore(
                relatedDocuments,
                documentId,
                basePathTag);
        }
    }

    private static OptionalDocumentId FindPdfWithBasePathTagCore(
        RelatedDocuments relatedDocuments,
        DocumentId documentId,
        BasePathTag basePathTag)
    {
        foreach (var relatedId in relatedDocuments.GetGroup(documentId).OrderBy(x => x.Value))
        {
            var document = relatedDocuments.Source.Get(relatedId);
            if (document.Format == DocumentFormat.Pdf
                && document.BasePath.Tag == basePathTag)
            {
                return relatedId;
            }
        }

        return OptionalDocumentId.Null;
    }
}

public readonly record struct DocumentGroupKey(DocumentId DocumentId, DocumentGroupId GroupId) 
    : IEquatable<DocumentGroupKey>
{
    public bool Equals(DocumentGroupKey other)
    {
        if (!other.GroupId.HasValue)
        {
            if (other.DocumentId == this.DocumentId)
            {
                Debug.Assert(!this.GroupId.HasValue);
                return true;
            }
            return false;
        }
        return this.GroupId == other.GroupId;
    }

    public override int GetHashCode()
    {
        // TODO: Collisions between GroupId and DocumentId are more likely.
        if (GroupId.HasValue)
        {
            return GroupId.GetHashCode();
        }
        return DocumentId.GetHashCode();
    }
}

public readonly record struct DocumentGroupId(int Value)
{
    public static DocumentGroupId Null => new(-1);
    [MemberNotNullWhen(true, nameof(Value))]
    public bool HasValue => Value >= 0;
}
