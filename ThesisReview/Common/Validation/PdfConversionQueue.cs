using WordPdfConversion;
using DocumentDatabase;
using Common;

namespace ThesisReview.Common;

public sealed class PdfConversionQueue
{
    private readonly HashSet<DocumentId> _enqueued = new();
    private readonly DocumentConversionBatchBuilder _builder;

    private readonly IDocxPdfConverter _converter;
    private readonly DocumentDb _documentDb;

    public PdfConversionQueue(
        IDocxPdfConverter converter,
        DocumentDb documentDb)
    {
        _builder = DocumentConversionBatchBuilder.Create();
        _converter = converter;
        _documentDb = documentDb;
    }

    public void Enqueue(DocumentConversionData item)
    {
        if (_enqueued.Add(item.OutputDocumentId))
        {
            _builder.AddDocument(item);
        }
    }

    public async ValueTask Flush(
        ErrorSink errorSink,
        CancellationToken cancellationToken)
    {
        var batch = _builder.Build(_documentDb);
        _enqueued.Clear();
        await _converter.ToPdf(batch, new(errorSink), cancellationToken);
    }
}

