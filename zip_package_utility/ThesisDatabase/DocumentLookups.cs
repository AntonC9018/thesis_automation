using DocumentDatabase;
using ThesisReview;

public readonly record struct ScannedThesisImageData(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

public sealed class ScannedImageDataLookup
{
    private readonly Dictionary<DocumentId, ExtractedThesisDocumentInfo> _dataByImage = new();

    public void Set(DocumentId imageId, ExtractedThesisDocumentInfo data)
    {
        _dataByImage[imageId] = data;
    }

    public void Set(ClassifiedThesisDocumentImage data)
    {
        Set(data.Id, data.Classification);
    }

    public ExtractedThesisDocumentInfo Get(DocumentId imageId)
    {
        return _dataByImage[imageId];
    }

    public IEnumerable<(DocumentId ImageId, ExtractedThesisDocumentInfo Data)> Get(DocumentIdsParameter imageIds)
    {
        foreach (var imageId in imageIds)
        {
            yield return (imageId, Get(imageId));
        }
    }
}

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
