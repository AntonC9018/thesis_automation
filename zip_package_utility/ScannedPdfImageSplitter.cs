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

        await Parallel.ForEachAsync(scannedPdfIds.Ids, cancellationToken, async (sourcePdfId, cancellationToken) =>
        {
            var sourceDoc = db.Get(sourcePdfId);
            lock (_gate)
            {
                relatedPaths.Add(sourceDoc.BasePathId, outputBasePathId);
            }

            RegisterOutput registerOutput = pageNumber =>
            {
                var imageFileName = $"source-{sourcePdfId.Value:D8}-page-{pageNumber:D4}.png";
                DocumentAccessor imageDoc;
                lock (_gate)
                {
                    imageDoc = db.EnsureDocument(new()
                    {
                        BasePath = outputBasePathId,
                        DocumentFormat = DocumentFormat1.Png,
                        FilePath = new(imageFileName),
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
}
