using DocumentDatabase;
using DocxConversion;
using Common;
using System.Collections.Immutable;

namespace ThesisReview.TemplateFill;

public static class DbDocxTemplateHelper
{
    private static async ValueTask<bool> ProcessTemplate<T>(
        TemplateFillBatch<T> batch,
        CancellationToken cancellationToken,
        ErrorSink errorSink)

        where T : notnull
    {
        var templateDoc = batch.Db.Get(batch.TemplateDocumentId);
        var templateSink = errorSink.ForTemplate(templateDoc.Id);

        foreach (var doc in batch.Documents)
        {
            var outputDoc = batch.Db.Get(doc.OutputDocumentId);
            await outputDoc.CloseStreams(cancellationToken);

            var documentSink = templateSink.ForOutputDocument(doc.OutputDocumentId);
            bool ok = await DocxTemplateApi.ProcessTemplate(
                outputFile: outputDoc.FullPath,
                templatePath: templateDoc.FullPath,
                model: doc.RenderData,
                cancellationToken: cancellationToken,
                errorSink: documentSink);
            _ = ok;
        }
        return true;
    }

    extension (ErrorSink sink)
    {
        // TODO: move
        public bool EnsureDocumentType(
            DocumentAccessor doc,
            DocumentFormat expectedFormat)
        {
            if (doc.Format != expectedFormat)
            {
                return false;
            }
            var err = new UnexpectedDocumentTypeError(doc.Id, expectedFormat);
            sink.Add(err);
            return true;
        }
    }
}

public readonly record struct TemplateFillData<T>(
    T RenderData,
    DocumentId OutputDocumentId)

    where T : notnull;

public readonly record struct TemplateFillBatch<T>(
    ImmutableArray<TemplateFillData<T>> Documents,
    DocumentId TemplateDocumentId,
    DocumentDb Db)

    where T : notnull
{
}

public sealed class TemplateFillBatchBuilderModel<T>
    where T : notnull
{
    public ImmutableArray<TemplateFillData<T>>.Builder Documents { get; } 
        = ImmutableArray.CreateBuilder<TemplateFillData<T>>();

    public OptionalDocumentId TemplateDocumentId { get; set; }
}

public readonly record struct TemplateFillBatchBuilderErrorSink()
{
    public void DocumentNotDocxError(DocumentId id)
    {
        var t = new UnexpectedDocumentTypeError(id, DocumentFormat.Docx);
        // ErrorSink.Add(t);
        throw new InvalidOperationException(t.ToString());
    }
}

public static class TemplateFillBatchBuilder
{
    public static TemplateFillBatchBuilder<T> Create<T>(
        DocumentDb documentDb,
        TemplateFillBatchBuilderErrorSink errorSink)

        where T : notnull
    {
        return new(
            Model: new(),
            Db: documentDb,
            errorSink);
    }

    extension<T>(TemplateFillBatchBuilderModel<T> model)
        where T : notnull
    {
        public TemplateFillBatchBuilder<T> Builder(
            DocumentDb db,
            TemplateFillBatchBuilderErrorSink errorSink)
        {
            return new(
                model,
                db,
                errorSink);
        }
    }
}

public readonly record struct TemplateFillBatchBuilder<T>(
    TemplateFillBatchBuilderModel<T> Model,
    DocumentDb Db,
    TemplateFillBatchBuilderErrorSink ErrorSink)

    where T : notnull
{
    // TODO: Maybe do DocxDocumentId
    public bool SetTemplate(DocumentId id)
    {
        if (EnsureDocx(id))
        {
            Model.TemplateDocumentId = id;
            return true;
        }
        return false;
    }

    public bool AddDocument(TemplateFillData<T> data)
    {
        if (EnsureDocx(data.OutputDocumentId))
        {
            Model.Documents.Add(data);
            return true;
        }
        return false;
    }

    public TemplateFillBatch<T> Build()
    {
        if (!Model.TemplateDocumentId.TryGetValue(out var id))
        {
            throw new InvalidOperationException("TemplateDocumentId not specified");
        }
        return new(
            Model.Documents.ToImmutable(),
            TemplateDocumentId: id,
            Db);
    }

    private bool EnsureDocx(DocumentId id)
    {
        var doc = Db.Get(id);
        if (doc.Format != DocumentFormat.Docx)
        {
            ErrorSink.DocumentNotDocxError(doc.Id);
            return false;
        }
        return true;
    }

}

public readonly record struct DocumentNotSpecifiedError(
    string Tag);

public readonly record struct UnexpectedDocumentTypeError(
    DocumentId DocumentId,
    DocumentFormat ExpectedFormat);

public static class ErrorSinkTemplateExtensions
{
    extension(ErrorSink sink)
    {
        public TemplateErrorSink1 ForTemplate(DocumentId templateId)
        {
            return new(templateId, sink);
        }
    }
}

public readonly record struct TemplateErrorSink1(
    DocumentId TemplateId,
    ErrorSink Sink)
{
    public TemplateErrorSink ForOutputDocument(DocumentId outputDocumentId)
    {
        return new(
            OutputDocumentId: outputDocumentId,
            TemplateId: TemplateId,
            Sink: Sink);
    }
}

public readonly record struct TemplateErrorSink(
    DocumentId OutputDocumentId,
    DocumentId TemplateId,
    ErrorSink Sink) 

    : IDocxTemplateErrorSink
{
    public readonly record struct DocumentTemplateError<TInner>(
        DocumentId OutputDocumentId,
        DocumentId TemplateId,
        TInner Inner);

    private DocumentTemplateError<TInner> Wrap<TInner>(TInner err) => new(
        OutputDocumentId: OutputDocumentId,
        TemplateId: TemplateId,
        Inner: err);
    private void Add1<TInner>(TInner err)
    {
        var wrapped = Wrap(err);
        Sink.Add(wrapped);
    }
    public void Add(DataWriteError err) => Add1(err);
    public void Add(TemplateGenerationError err) => Add1(err);
}

