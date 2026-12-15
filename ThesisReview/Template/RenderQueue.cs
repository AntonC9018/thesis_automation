using DocumentDatabase;
using Common;
using ThesisReview.Common;
using Anton.Utilities.DependencyInjection;
using System.Runtime.CompilerServices;

namespace ThesisReview.TemplateFill;

public readonly record struct TemplateRenderContext(
    ErrorSink ErrorSink,
    ValidationContext ValidationContext,
    CancellationToken CancellationToken);

public interface IRenderQueueFlush
{
    public ValueTask Flush(TemplateRenderContext context); 
}
public interface IRenderQueueBase : IRenderQueueFlush
{
}
public interface IRenderQueue<TBuilderModel> : IRenderQueueBase
{
    public ValueTask<OptionalDocumentId> Enqueue(
        TBuilderModel model,
        ErrorSink errorSink);
}

public readonly record struct OutputDocumentAlreadyExistsError(FullFilePath Name)
{
}

public sealed class RenderQueue<TBuilderModel, TTemplateModel>(
    DocumentType _documentType,
    IBuilderOps<TBuilderModel, TTemplateModel> _ops,
    NamingFunc<TBuilderModel> _namingFunc,
    LocalizationProvider _localization,
    UniquePathDocumentDb _db,
    ITemplateSelector<TBuilderModel> _templateSelector)

    : IRenderQueue<TBuilderModel>

    where TBuilderModel : notnull
    where TTemplateModel : notnull
{
    private readonly List<TemplateFillBatchBuilderModel<TTemplateModel>> _batches = new();
    // public IEnumerable<TemplateFillBatchBuilderModel<TTemplateModel>> Batches => _batches;
    //
    private TemplateFillBatchBuilder<TTemplateModel> Builder(TemplateFillBatchBuilderModel<TTemplateModel> it)
    {
        return it.Builder(_db.Source, new());
    }

    public async ValueTask<OptionalDocumentId> Enqueue(
        TBuilderModel model,
        ErrorSink errorSink)
    {
        var opsContext = new TemplateModelBuildContext(_localization, errorSink);
        if (!_ops.Validate(model, opsContext))
        {
            return OptionalDocumentId.Null;
        }
        var templateModel = _ops.Build(model, opsContext);
        if (templateModel is null)
        {
            return OptionalDocumentId.Null;
        }

        var outputPath = _namingFunc(model);
        var outputData = new RequiredDocumentData
        {
            DocumentFormat = DocumentFormat.Docx,
            FilePath = new(WithExtension(
                path: outputPath,
                format: DocumentFormat.Docx)),
            DocumentType = _documentType,
            BasePath = BasePathId.None,
        };
        if (!_db.TryAddDocument(outputData, out var doc))
        {
            errorSink.Add(new OutputDocumentAlreadyExistsError(doc.FullPath));
        }

        var templateId = _templateSelector.SelectTemplate(model);
        var batch = _batches.Find(x => x.TemplateDocumentId == templateId);
        if (batch is null)
        {
            batch = new();
            Builder(batch).SetTemplate(templateId);
            _batches.Add(batch);
        }

        _ = Builder(batch).AddDocument(new()
        {
            OutputDocumentId = doc.Id,
            RenderData = templateModel,
        });
        return doc.Id;
    }

    private static string WithExtension(string path, DocumentFormat format)
    {
        var extension = $".{format.Extension}";
        if (path.EndsWith(
            value: extension,
            comparisonType: OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            return path;
        }

        return path + extension;
    }

    public async ValueTask Flush(TemplateRenderContext context)
    {
        foreach (var batchModel in _batches)
        {
            var batch = Builder(batchModel).Build();
            var runner = context.CreateRunner(batch);
            await runner.ValidateBefore();
            await runner.Process();
            await runner.ValidateAfter();
        }
    }
}

public readonly record struct TemplateConversionRunner<TModel>(
    TemplateFillBatch<TModel> Batch,
    TemplateRenderContext Context)

    where TModel : notnull
{
    public BatchValidationProxy<TModel> ValidationProxy() 
        => Context.ValidationContext.BatchProxy(Batch, Context.ErrorSink, Context.CancellationToken);
    public ValueTask ValidateBefore() => ValidationProxy().ValidateBefore();
    public ValueTask<bool> Process()
    {
        // TODO: Only process the documents that have not failed validation.
        return DbDocxTemplateHelper.ProcessTemplate(
            Batch,
            Context.CancellationToken,
            Context.ErrorSink);
    }
    public ValueTask ValidateAfter() => ValidationProxy().ValidateAfter();
}

public static class TemplateHelper
{
    public static TemplateConversionRunner<TModel> CreateRunner<TModel>(
        this TemplateRenderContext context,
        TemplateFillBatch<TModel> batch)

        where TModel : notnull
    {
        return new(batch, context);
    }
}

public sealed class RenderQueueProvider
{
    private readonly Dictionary<Type, IRenderQueueBase> _map;

    public RenderQueueProvider(IEnumerable<IRenderQueueBase> queues)
    {
        _map = queues.ToDictionary((x) => 
        {
            var t = x.GetType();
            var ret = t.GetTypeArgumentsOfImplementationOfGenericInterface(typeof(IRenderQueue<>))!;
            return ret[0];
        });
    }

    public IRenderQueue<TBuilderModel>? Find<TBuilderModel>()
        where TBuilderModel : notnull
    {
        if (_map.TryGetValue(typeof(TBuilderModel), out var queue))
        {
            return (IRenderQueue<TBuilderModel>) queue;
        }
        return null;
    }
}

public static class RenderQueueExtensions
{
    extension (RenderQueueProvider p)
    {
        public ValueTask<OptionalDocumentId> Enqueue<TBuilderModel>(
            TBuilderModel model,
            ErrorSink errorSink)
            where TBuilderModel : notnull
        {
            var x = p.Find<TBuilderModel>();
            if (x == null)
            {
                throw new InvalidOperationException($"Expected to find queue for type {typeof(TBuilderModel)}");
            }
            return x.Enqueue(model, errorSink);
        }
    }
}
