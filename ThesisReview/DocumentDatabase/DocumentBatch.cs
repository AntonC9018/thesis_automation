using System.Diagnostics;
using DocumentDatabase;

namespace ThesisReview;

// Checks that it's sorted in debug.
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
