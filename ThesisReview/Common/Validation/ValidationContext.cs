using WordPdfConversion;
using DocumentDatabase;
using ThesisReview.TemplateFill;
using Common;
using DocxConversion;
using UglyToad.PdfPig;

namespace ThesisReview.Common;

public sealed class ValidationContext : IAsyncDisposable
{
    private readonly List<IValidatorBase> _validators;

    public ValidationContext()
    {
        _validators = new();
    }

    public void Add<T>(ITemplateBatchValidator<T> validator)
        where T : notnull
    {
        _validators.Add(validator);
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    internal IEnumerable<ITemplateBatchValidator<TModel>> GetValidators<TModel>()
        where TModel : notnull
    {
        return _validators.OfType<ITemplateBatchValidator<TModel>>();
    }

    public BatchValidationProxy<TModel> BatchProxy<TModel>(
        TemplateFillBatch<TModel> batch,
        ErrorSink errorSink,
        CancellationToken cancellationToken)

        where TModel : notnull
    {
        return new(
            this,
            new(batch, errorSink, cancellationToken));
    }

}

public readonly record struct BatchValidationProxy<TModel>(
    ValidationContext Context,
    BatchValidationParams<TModel> Params)

    where TModel : notnull
{
    public async ValueTask ValidateBefore()
    {
        foreach (var x in Context.GetValidators<TModel>())
        {
            await x.Before(Params);
        }
    }

    public async ValueTask ValidateAfter()
    {
        foreach (var x in Context.GetValidators<TModel>())
        {
            await x.After(Params);
        }
    }
}


public readonly record struct BatchValidationParams<TModel>(
    TemplateFillBatch<TModel> Batch,
    ErrorSink ErrorSink,
    CancellationToken CancellationToken)

    where TModel : notnull
{
}

public interface IValidatorBase
{
}
public interface ITemplateBatchValidator<TModel> : IValidatorBase
    where TModel : notnull
{
    public ValueTask Before(BatchValidationParams<TModel> p);
    public ValueTask After(BatchValidationParams<TModel> p);
}

public sealed class PageCountValidator<TModel>(
    RelatedDocuments _relatedDocuments,
    PdfConversionQueue _pdfConversionQueue) 
    : ITemplateBatchValidator<TModel> 

    where TModel : notnull
{
    public ValueTask Before(BatchValidationParams<TModel> p)
    {
        if (p.Batch.Db != _relatedDocuments.Source.Source)
        {
            throw new NotImplementedException();
        }

        foreach (var doc in p.Batch.Documents.AsSpan())
        {
            var outputDoc = p.Batch.Db.Get(doc.OutputDocumentId);
            var pdfDocId = _relatedDocuments.GetOrCreateTemp(doc.OutputDocumentId, DocumentFormat.Pdf);
            _pdfConversionQueue.Enqueue(new()
            {
                InputDocumentId = outputDoc.Id,
                OutputDocumentId = pdfDocId,
            });
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask After(BatchValidationParams<TModel> p)
    {
        // NOTE: 
        // Assumes files were not removed. 
        // This should be handled in the final version.
        await _pdfConversionQueue.Flush(p.ErrorSink, p.CancellationToken);

        var failedDocs = GetFailedDocs(p.ErrorSink);
        var db = p.Batch.Db;
        var errorSink = p.ErrorSink;
        await Parallel.ForEachAsync(p.Batch.Documents.AsEnumerable(), p.CancellationToken, (doc, cancellationToken) =>
        {
            var optionalPdfDocId = _relatedDocuments.Get(doc.OutputDocumentId, DocumentFormat.Pdf);
            if (!optionalPdfDocId.TryGetValue(out var pdfDocId))
            {
                return ValueTask.CompletedTask;
            }

            if (failedDocs.Contains(pdfDocId) || failedDocs.Contains(doc.OutputDocumentId))
            {
                return ValueTask.CompletedTask;
            }
            
            // TODO: Can parallelize
            var pdfDoc = db.Get(pdfDocId);
            // Safe, because these don't overlap
            var readStream = pdfDoc.ReadStream();
            int pageCount;
            try
            {
                pageCount = PdfPageCountHelpers.CountPages(readStream);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                errorSink.Add(new DocxPdfConversionError(
                    DocumentId: pdfDocId,
                    RecordedException: e,
                    Reason: ErrorReason.OutputError));
                return ValueTask.CompletedTask;
            }

            if (pageCount != 1)
            {
                var err = new SinglePageValidationError(
                    pdfDocId,
                    ActualPageCount: pageCount);
                errorSink.Add(err);
            }
            return ValueTask.CompletedTask;
        });
    }

    // TODO: Should use a shared abstraction
    private static HashSet<DocumentId> GetFailedDocs(
        ErrorSink errorSink)
    {
        var failedDocs = new HashSet<DocumentId>();
        foreach (var err in errorSink.UseAllErrors())
        {
            if (err is DocxPdfConversionError docxErr)
            {
                failedDocs.Add(docxErr.DocumentId);
            }
        }
        return failedDocs;
    }
}

public readonly record struct SinglePageValidationError(
    DocumentId DocumentId,
    int ActualPageCount);

file static class PdfPageCountHelpers
{
    public static int CountPages(Stream pdfStream)
    {
        if (pdfStream.CanSeek)
        {
            pdfStream.Position = 0;
        }

        pdfStream.Position = 0;

        using var document = PdfDocument.Open(pdfStream);
        return document.NumberOfPages;
    }
}
