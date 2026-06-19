using DocumentDatabase;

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

public sealed class ImageStudentLookup
{
    private readonly Dictionary<DocumentId, LocalStudentId> _studentByImage = new();

    public void Set(
        DocumentId imageId,
        LocalStudentId studentId)
    {
        _studentByImage[imageId] = studentId;
    }

    public bool TryGet(
        DocumentId imageId,
        out LocalStudentId studentId)
    {
        return _studentByImage.TryGetValue(imageId, out studentId);
    }
}

public sealed class PackageStudentLookup
{
    private readonly Dictionary<DocumentId, LocalStudentId> _studentByPackage = new();

    public void Set(
        DocumentId packageId,
        LocalStudentId studentId)
    {
        _studentByPackage[packageId] = studentId;
    }

    public bool TryGet(
        DocumentId packageId,
        out LocalStudentId studentId)
    {
        return _studentByPackage.TryGetValue(packageId, out studentId);
    }
}
