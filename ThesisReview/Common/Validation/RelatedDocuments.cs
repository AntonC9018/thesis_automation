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

    public void Add(DocumentId a, DocumentId b)
    {
        _relations.EnsureCapacity(_relations.Count + 2);
        ref var seta = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, a, out bool existsa);
        ref var setb = ref CollectionsMarshal.GetValueRefOrAddDefault(_relations, b, out bool existsb);
        Set set;
        if (!existsa && !existsb)
        {
            var gid = NextGroupId();
            set = new(gid, [a, b]);
        }
        else if (existsa)
        {
            set = seta!;
            set.Docs.Add(b);
        }
        else
        {
            set = setb!;
            set.Docs.Add(a);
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


