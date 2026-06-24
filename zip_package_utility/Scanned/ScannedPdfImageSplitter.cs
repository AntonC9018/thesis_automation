using Common;
using DocumentDatabase;
using ScheduleLib;
using ThesisReview;
using ThesisReview.Common;

public readonly record struct SplitImage(
    DocumentId ImageId,
    DocumentId SourceDocumentId);

public readonly record struct SplitPdfIntoImagesCommand(
    DocumentBatch Pdfs,
    BasePathId Output);

public sealed class ScannedPdfSplitterRuns(
    TaskExecutionContext _context) : IRunWriter<SplitPdfToImagesResult>
{
    public void Write(SplitPdfToImagesResult result)
    {
        var dependencies = _context.DataService<IWriteDocumentDependencies>();
        var relatedDocs = _context.DataService<RelatedDocuments>();

        foreach (var i in result.Items)
        {
            dependencies
                .Document(i.ImageId)
                .DependsOn(i.SourceDocumentId);
            relatedDocs.Add(i.ImageId, i.SourceDocumentId);

            // TODO: save the rest (depends on how we use it)
        }
    }
}

public interface IRunWriter<T>
{
    public void Write(T result);
}

public static class RunExtensions
{
    extension (TaskExecutionContext context)
    {
        public void RegisterRunResult<T>(T result)
        {
            var writer = context.DataService<IRunWriter<T>>();
            writer.Write(result);
        }
    }
}

public readonly record struct SplitPdfToImagesResult(
    List<SplitImage> Items);

public sealed class ScannedPdfImageSplitter
{
    private const float PdfImagePageScale = 4.27f;

    public async Task<SplitPdfToImagesResult> SplitToImages(
        TaskExecutionContext context,
        SplitPdfIntoImagesCommand command)
    {
        var result = new List<SplitImage>();
        var runDirectoryName = Guid.NewGuid().ToString("N");

        await Parallel.ForEachAsync(
            command.Pdfs.Ids.Index(),
            context.CancellationToken,
            async (sourcePdf, cancellationToken) =>
        {
            var sourcePdfId = sourcePdf.Item;
            var sourceDoc = context.Documents.Get(sourcePdfId);

            RegisterOutput registerOutput = pageNumber =>
            {
                var imageFileName = $"source-{sourcePdf.Index:D4}-page-{pageNumber:D4}.png";
                var imageFilePath = System.IO.Path.Combine(runDirectoryName, imageFileName);

                DocumentAccessor imageDoc;
                lock (context.ConcurrencyLock)
                {
                    bool exists = context.Documents.TryAddDocument(new()
                    {
                        BasePath = command.Output,
                        DocumentFormat = DocumentFormat1.Png,
                        FilePath = new(imageFilePath),
                        DocumentType = DocumentType.ScannedImage,
                    }, out imageDoc);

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
        var ret = new SplitPdfToImagesResult(result);

        // context.WriteRunResult(ret);
        return ret;
    }
}

