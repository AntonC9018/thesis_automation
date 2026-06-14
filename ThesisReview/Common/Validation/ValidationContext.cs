using WordPdfConversion;
using DocumentDatabase;
using ThesisReview.TemplateFill;
using Common;
using DocxConversion;
using UglyToad.PdfPig;

namespace ThesisReview.Common;

public sealed class ValidationContext : IAsyncDisposable
{
    private readonly PageCountValidator? _validator;
    private readonly ErrorSink _errorSink;

    public ValidationContext(
        ErrorSink errorSink,
        PageCountValidator? validator)
    {
        _errorSink = errorSink;
        _validator = validator;
    }

    public ValueTask DisposeAsync()
    {
        throw new NotImplementedException();
    }

    public void PrepareBatch<TModel>(TemplateFillBatch<TModel> batch)
        where TModel : notnull
    {
        if (_validator is { } v)
        {
            v.Before(batch, _errorSink);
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

public sealed class PageCountValidator(
    RelatedDocuments _relatedDocuments,
    PdfConversionQueue _pdfConversionQueue)
{
    public ValueTask Before<TModel>(BatchValidationParams<TModel> p)
        where TModel : notnull
    {
        if (p.Batch.Db != _relatedDocuments.Source)
        {
            throw new NotImplementedException();
        }

        foreach (var doc in p.Batch.Documents)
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


    // TODO: Should use a shared abstraction
    private static HashSet<DocumentId> GetFailedDocs(
        ErrorSink errorSink)
    {
        var failedDocs = new HashSet<DocumentId>();
        foreach (var err in errorSink.AllErrors)
        {
            if (err is DocxPdfConversionError docxErr)
            {
                failedDocs.Add(docxErr.DocumentId);
            }
        }
        return failedDocs;
    }

    public async ValueTask After<TModel>(BatchValidationParams<TModel> p)
        where TModel : notnull
    {
        await _pdfConversionQueue.Flush(p.ErrorSink, p.CancellationToken);

        var failedDocs = GetFailedDocs(p.ErrorSink);
        var db = p.Batch.Db;
        var errorSink = p.ErrorSink;
        await Parallel.ForEachAsync(p.Batch.Documents, p.CancellationToken, async (doc, cancellationToken) =>
        {
            var optionalPdfDocId = _relatedDocuments.Get(doc.OutputDocumentId, DocumentFormat.Pdf);
            if (optionalPdfDocId.TryGetValue(out var pdfDocId))
            if (failedDocs.Contains(pdfDocId))
            {
                return;
            }
            
            // TODO: Can parallelize
            var pdfDoc = db.Get(pdfDocId);
            var readStream = await pdfDoc.ReadStream(cancellationToken);
            int pageCount = PdfPageCountHelpers.CountPages(readStream);
            if (pageCount != 1)
            {
                var err = new SinglePageValidationError(
                    pdfDocId,
                    ActualPageCount: pageCount);
                errorSink.Add(err);
            }
        });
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

        using var document = PdfDocument.Open(pdfStream);
        return document.NumberOfPages;
    }
}

