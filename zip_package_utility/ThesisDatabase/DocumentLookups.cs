using DocumentDatabase;
using ThesisReview;

public readonly record struct ScannedThesisImageData(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

public sealed class DocumentThesisLookup
{
    private readonly Dictionary<DocumentId, ThesisId> _thesisByDocument = new();

    public void Set(
        DocumentId documentId,
        ThesisId thesisId)
    {
        _thesisByDocument[documentId] = thesisId;
    }

    public bool TryGet(
        DocumentId documentId,
        out ThesisId thesisId)
    {
        return _thesisByDocument.TryGetValue(documentId, out thesisId);
    }
}

public sealed class PackageThesisLookup
{
    private readonly Dictionary<DocumentId, ThesisId> _thesisByPackage = new();

    public void Set(
        DocumentId packageId,
        ThesisId thesisId)
    {
        _thesisByPackage[packageId] = thesisId;
    }

    public bool TryGet(
        DocumentId packageId,
        out ThesisId thesisId)
    {
        return _thesisByPackage.TryGetValue(packageId, out thesisId);
    }
}
