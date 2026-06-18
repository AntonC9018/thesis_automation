using DocumentDatabase;
using ThesisReview.Common;

public sealed class ScannedPdfImageSplitter(
    IDocumentDb db,
    RelatedDocuments relatedDocuments,
    RelatedPaths relatedPaths)
{
    private const float PdfImagePageScale = 4.27f;
    private readonly object _gate = new();

    public async Task<IReadOnlyList<DocumentId>> SplitToImages(
        DocumentIdsParameter scannedPdfIds,
        BasePathId outputBasePathId,
        CancellationToken cancellationToken)
    {
        var imageIds = new List<DocumentId>();
        var runDirectoryName = Guid.NewGuid().ToString("N");
        var sources = scannedPdfIds.Ids
            .Select((id, index) => new SourcePdfToSplit(
                Id: id,
                Ordinal: index + 1))
            .ToArray();

        await Parallel.ForEachAsync(sources, cancellationToken, async (sourcePdf, cancellationToken) =>
        {
            var sourcePdfId = sourcePdf.Id;
            var sourceDoc = db.Get(sourcePdfId);
            lock (_gate)
            {
                relatedPaths.Add(
                    a: sourceDoc.BasePathId,
                    b: outputBasePathId);
            }

            RegisterOutput registerOutput = pageNumber =>
            {
                var imageFileName = $"source-{sourcePdf.Ordinal:D4}-page-{pageNumber:D4}.png";
                var imageFilePath = Path.Combine(runDirectoryName, imageFileName);
                DocumentAccessor imageDoc;
                lock (_gate)
                {
                    imageDoc = db.EnsureDocument(new()
                    {
                        BasePath = outputBasePathId,
                        DocumentFormat = DocumentFormat1.Png,
                        FilePath = new(imageFilePath),
                    });
                    relatedDocuments.Add(sourcePdfId, imageDoc.Id);
                    imageIds.Add(imageDoc.Id);
                }

                return imageDoc.FullPath;
            };

            await using var inputStream = sourceDoc.OpenReadStream();
            await PdfImageSplitter.SplitToImages(
                pdfStream: inputStream,
                registerOutput: registerOutput,
                cancellationToken: cancellationToken,
                scale: PdfImagePageScale);
        });

        return imageIds
            .OrderBy(x => x.Value)
            .ToArray();
    }

    private readonly record struct SourcePdfToSplit(
        DocumentId Id,
        int Ordinal);
}
