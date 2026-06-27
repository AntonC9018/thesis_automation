using Common;
using DocumentDatabase;
using DocumentDatabase.Persistence.Abstractions;
using ScheduleLib;
using ThesisReview;
using ThesisReview.Common;

public readonly record struct SplitImage(
    DocumentId ImageId,
    DocumentId SourceDocumentId) : IComparable<SplitImage>
{
    public int CompareTo(SplitImage other)
    {
        return ImageId.CompareTo(other.ImageId);
    }

    public override int GetHashCode()
    {
        return ImageId.GetHashCode();
    }
}

public readonly record struct SplitPdfIntoImagesCommand(
    DocumentBatch Pdfs,
    BasePathId Output);

// TODO: Add class for mapping storage
// TODO: Add loader for needed data from db, fill up storage with it
// TODO: Add reader that stores the run results
// TODO: Add support of this to persistence queue
public sealed class ScannedPdfSplitterRuns(
    IWriteDocumentDependencies _dependencies,
    RelatedDocuments _relatedDocs) : IRunWriter<SplitPdfToImagesResult>
{
    public void WriteRunResult(
        TaskExecutionContext context,
        SplitPdfToImagesResult result)
    {
        _ = context;

        foreach (var i in result.Items)
        {
            _dependencies
                .Document(i.ImageId)
                .DependsOn(i.SourceDocumentId);
            _relatedDocs.Add(i.ImageId, i.SourceDocumentId);

            // TODO: save the rest (depends on how we use it)
        }
    }
}

// TODO: Should append to this split results failed to classify from the previous runs.
// 1. Run loader to load failed results (specific method), looking at run data.
//    Should just return the split images to rerun.
//    Only include documents marked as existing in the query.
// 2. Make sure the documents exist and the source documents exist.
//    Maybe should mark all non-existent documents before this to simplify this?
// 3. Merge them with the split result from this run.
public sealed class ImagesFailedClassificationLoader
{
    public ValueTask<List<SplitImage>> Get(TaskExecutionContext context)
    {
        throw new NotImplementedException();
    }
}


public readonly record struct SplitPdfToImagesResult(
    List<SplitImage> Items);

public sealed class ScannedPdfImageSplitter(
    IRunWriter<SplitPdfToImagesResult> _runWriter)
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

        _runWriter.WriteRunResult(context, ret);
        return ret;
    }
}

