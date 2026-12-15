using Common;
using DocumentDatabase;
using DocumentDatabase.Persistence.Abstractions;
using Anton.Utilities;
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
public sealed class ScannedPdfSplitterDependencyWriter(
    IWriteDocumentDependencies _dependencies,
    RelatedDocuments _relatedDocs) : IRunWriterHandler<SplitPdfToImagesResult>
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
        }
    }
}

public readonly record struct SourceScannedPdfId(DocumentId Id);

public sealed class SplitImagesLoader : IChangedDocumentLoader<SourceScannedPdfId>
{
    public ValueTask<SelectChangedDocumentsResult<SourceScannedPdfId>> GetChangedDocuments(
        TaskExecutionContext context,
        IEnumerable<DocumentId> idsToInclude)
    {
        // TODO:
        // 1. see if all the ids are already in cache
        // 2. load ids that aren't in cache
        // 3. will have the new records returned sorted, and the existing documents can be indexed / are also sorted.
        throw new NotImplementedException();
    }
}

public readonly record struct 

public sealed class ImageClassificationLoader : IChangedDocumentLoader<>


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

