using DocumentDatabase;
using DocxConversion;
using Common;
using System.Collections.Immutable;

namespace ThesisReview.TemplateFill;

public static class DbDocxTemplateHelper
{
    public static async ValueTask<bool> ProcessTemplate<T>(
        TemplateFillBatch<T> batch,
        CancellationToken cancellationToken,
        ErrorSink errorSink)

        where T : notnull
    {
        var templateDoc = batch.Db.Get(batch.TemplateDocumentId);
        var templateSink = errorSink.ForTemplate(templateDoc.Id);

        var len = batch.Documents.Length;
        for (int i = 0; i < len; i++)
        {
            var doc = batch.Documents.AsSpan()[i];
            var outputDoc = batch.Db.Get(doc.OutputDocumentId);
            await outputDoc.CloseStreams(cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(outputDoc.FullPath)!);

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

public abstract class TemplateFillBatchBuilderModelBase
{
    public OptionalDocumentId TemplateDocumentId { get; set; }
}

public sealed class TemplateFillBatchBuilderModel<T> 
    : TemplateFillBatchBuilderModelBase
    where T : notnull
{
    public ImmutableArray<TemplateFillData<T>>.Builder Documents { get; } 
        = ImmutableArray.CreateBuilder<TemplateFillData<T>>();
}

public readonly record struct TemplateFillBatchBuilderErrorHandler()
{
    public void DocumentNotDocxError(DocumentId id)
    {
        var t = new UnexpectedDocumentTypeError(id, DocumentFormat.Docx);
        // ErrorSink.Add(t);
        throw new InvalidOperationException(t.ToString());
    }

    public void TemplateDocumentNotSpecified(string tag)
    {
        var t = new TemplateDocumentNotSpecifiedError(tag);
        throw new InvalidOperationException(t.ToString());
    }
}

public readonly record struct TemplateDocumentNotSpecifiedError(
    string Tag);

public static class TemplateFillBatchBuilder
{
    public static TemplateFillBatchBuilder<T> Create<T>(
        DocumentDb documentDb,
        TemplateFillBatchBuilderErrorHandler errorSink)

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
            TemplateFillBatchBuilderErrorHandler errorSink)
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
    TemplateFillBatchBuilderErrorHandler errorHandler)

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
            errorHandler.TemplateDocumentNotSpecified(typeof(T).Name);
            // This doesn't make sense here?
            return default;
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
            errorHandler.DocumentNotDocxError(doc.Id);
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
