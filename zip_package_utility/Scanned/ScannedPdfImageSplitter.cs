using Common;
using DocumentDatabase;
using ScheduleLib;
using ThesisReview;

public readonly record struct SplitImage(
    DocumentId ImageId,
    DocumentId SourceDocumentId);

public interface IWriteDocumentDependencies
{
    internal void SetDependency(
        DocumentId dependency,
        DocumentId dependent);
}

public struct DocumentDependencyBuilder(
    DocumentId _id,
    IWriteDocumentDependencies _impl)
{
    public void DependsOn(DocumentId dependency)
    {
        _impl.SetDependency(
            dependency: dependency,
            dependent: _id);
    }
}

public static class WriteDocumentDependenciesExtensions
{
    extension (IWriteDocumentDependencies self)
    {
        public DocumentDependencyBuilder Document(DocumentId id) => new(id, self);
    }
}

public interface IReadDocumentDependencies
{
}

public sealed class ScannedPdfImageSplitter(
    IWriteDocumentDependencies dependencies)
{
    private const float PdfImagePageScale = 4.27f;
    private readonly object _gate = new();

    public async Task<List<SplitImage>> SplitToImages(
        TaskExecutionContext context,
        DocumentBatch scannedPdfIds,
        BasePathId outputBasePathId)
    {
        var result = new List<SplitImage>();
        var runDirectoryName = Guid.NewGuid().ToString("N");

        await Parallel.ForEachAsync(
            scannedPdfIds.Ids.WithIndex(),
            context.CancellationToken,
            async (sourcePdf, cancellationToken) =>
        {
            var sourcePdfId = sourcePdf.Item;
            var sourceDoc = context.Documents.Get(sourcePdfId);

            RegisterOutput registerOutput = pageNumber =>
            {
                var imageFileName = $"source-{sourcePdf.Index:D4}-page-{pageNumber:D4}.png";
                var imageFilePath = Path.Combine(runDirectoryName, imageFileName);
                DocumentAccessor imageDoc;
                lock (_gate)
                {
                    bool exists = context.Documents.TryAddDocument(new()
                    {
                        BasePath = outputBasePathId,
                        DocumentFormat = DocumentFormat1.Png,
                        FilePath = new(imageFilePath),
                    }, out imageDoc);

                    dependencies
                        .Document(imageDoc.Id)
                        .DependsOn(sourcePdfId);

                    result.Add(new(
                        ImageId: imageDoc.Id,
                        SourceDocumentId: sourcePdfId));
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

        result.SortBy(x => (x.SourceDocumentId, x.ImageId));
        return result;
    }
}
