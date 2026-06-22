using DocumentDatabase;
using ThesisReview;

public readonly record struct ScannedThesisImageData(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

public sealed class DocumentThesisLookup
{
    private readonly Dictionary<DocumentId, LocalThesisId> _thesisByDocument = new();

    public void Set(
        DocumentId documentId,
        LocalThesisId thesisId)
    {
        _thesisByDocument[documentId] = thesisId;
    }

    public bool TryGet(
        DocumentId documentId,
        out LocalThesisId thesisId)
    {
        return _thesisByDocument.TryGetValue(documentId, out thesisId);
    }
}

public sealed class PackageThesisLookup
{
    private readonly Dictionary<DocumentId, LocalThesisId> _thesisByPackage = new();

    public void Set(
        DocumentId packageId,
        LocalThesisId thesisId)
    {
        _thesisByPackage[packageId] = thesisId;
    }

    public bool TryGet(
        DocumentId packageId,
        out LocalThesisId thesisId)
    {
        return _thesisByPackage.TryGetValue(packageId, out thesisId);
    }
}
