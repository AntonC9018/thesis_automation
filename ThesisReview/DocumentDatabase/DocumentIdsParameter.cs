using System.Diagnostics;
using DocumentDatabase;

namespace ThesisReview;

public readonly record struct DocumentBatch(IEnumerable<DocumentId> Ids)
{
    public IEnumerator<DocumentId> GetEnumerator()
    {
        var previous = default(DocumentId);
        var hasPrevious = false;
        foreach (var value in Ids)
        {
            if (hasPrevious)
            {
                Debug.Assert(previous.Value <= value.Value);
            }
            previous = value;
            hasPrevious = true;
            yield return value;
        }
    }
}
