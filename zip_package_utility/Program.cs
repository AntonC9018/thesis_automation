using System.Diagnostics;
using CommandDotNet;
using Common;
using DocumentDatabase;
using DocumentDatabase.Persistence.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ScheduleLib;
using ScheduleLib.Theses.Parsing;
using ThesisReview;
using ThesisReview.Cli;
using ThesisReview.Common;

using var sp = ExecutionHelper.CreateServiceProvider(services =>
{
    services.AddSingleton<CliDependencyResolver>();
    services.ConfigureOptions<ApplyGlobalSettingsOverrides>();
    services.AddAmbient<BaseExecutionContext>(ServiceLifetime.Scoped);
    services.AddAmbient<TaskExecutionContext>(ServiceLifetime.Scoped);
    services.AddAmbient<ThesisWorkbookDomain>(ServiceLifetime.Scoped);
});

var builder = new AppRunner<Program>();
var runner = builder.UseDependencyResolver(
    sp.GetRequiredService<CliDependencyResolver>());
return await runner.RunAsync();

sealed class CliApp
{
    public async Task<int> Interceptor(
        InterceptorExecutionDelegate next,
        GlobalSettingsArgs args,
        CliDependencyResolver di,
        CancellationToken cancellationToken)
    {
        di.SetAmbient(args);

        await using var scope = di.BeginScope();
        // Not sure which order yet (before or after the scope).
        var baseContext = ExecutionHelper.CreateBaseExecutionContext(di, cancellationToken);
        di.SetAmbient(baseContext);

        var thesesPath = di.GetRequiredService<IOptions<ThesisWorkbookSettings>>().Value.Path;
        var taskExecutionContext = await ExecutionHelper.CreateTaskExecutionContext(
            baseContext,
            di,
            thesesPath);
        di.SetAmbient(taskExecutionContext);

        var ret = await next();
        return ret;
    }

    public async Task PackUpZips(
        TaskExecutionContext context,
        DocumentImporter importer,
        ThesisWorkbookDomain uni,
        ScannedPdfImageSplitter pdfSplitter,
        ScannedThesisDocumentClassifier imageClassifier,
        PackageWriter packageWriter,
        PersistanceQueueRunner persistance,
        ThesisToDocumentAssigner thesisToDocumentAssigner,
        SplitImagesLoader imagesFailedClassificationLoader,
        ThesisPdfWithoutAssignmentLoader failedThesisDocumentLoader,
        DirtyDocumentsDb dirtyDocuments,
        AssignerFactory assignerFactory)
    {
        var imported = await importer.ImportAll(
            context,
            [
                DocumentType.ThesisPdf, 
                DocumentType.ScannedPdf,
                // Might have a bug here if it imported images not completed on previous run,
                // which don't have the run information or relations attached.
                // Such images should be ignored (may be ignored later).
                DocumentType.ScannedImage,
                DocumentType.ScannedDocumentPackage,
            ]);
        var scannedImagesOutputId = context.FindOutputPath(BasePathTag.ScannedImage);
        var packageOutputId = context.FindOutputPath(BasePathTag.ZipPackage);
        await persistance.Flush(context);

        var newlyClassifiedImages = await SplitAndClassifyImages(
            imported[DocumentType.ScannedPdf].NewOrUpdated,
            context,
            scannedImagesOutputId,
            pdfSplitter,
            imagesFailedClassificationLoader,
            imageClassifier);
        var thesesToAssign = Helper.SelectChangedDocuments(
            context,
            );

        await persistance.Flush(context);

        // 1. Ignore old document that have been overtaken
        // 2. Find old documents and files they produced
        // 3. Remove dependencies on old documents, add dependency on new document
        // 4. Only consider last matching.

        // TODO: Get as argument maybe.
        LocalThesisId[] forceChangeThesisIds = [];
        UnassignThesesFromDocuments(forceChangeThesisIds);



        // TODO: Implement this kind of API instead
        await using var assigner = assignerFactory.CreateAssigner(context);

        // TODO: Check if the file exists on disk, if not, add error to sink and skip that.

        // ThesisPdf -> Thesis
        var newlyAssignedTheses = assigner.AssignThesesToThesisPdfs(thesesToAssign.Ids);
        // ScannedImage -> Thesis
        var newlyAssignedImages = assigner.AssignThesesToClassifiedImages(newlyClassifiedImages.Items);

        using var packagesBuilder = PackageCollection.CreateBuilder(context);
        packagesBuilder.AddThesisPdfs(newAssignedTheses);
        packagesBuilder.AddScannedImages(newAssignedImages);
        // Incomplete packages are not output.
        var packages = await packagesBuilder.Build();

        // In the end, we end up with only clean packages that have all documents without errors output.
        var packageResults = await packageWriter.WritePackages(
            context,
            packages: packages,
            outputBasePathId: packageOutputId);
        // Save the changes
        await persistance.Flush(context);

        // For now, log errors as the very last step.
        // This can be later changed to flushing the errors after each operation
        // by configuring the handler used to add errors (called IErrorAdder currently).
        {
            ErrorPresenter presenter = new();
            presenter.SetFallback(err =>
            {
                return $"{err.GetType().Name}: {err}";
            });
            // TODO: Have better display of all the errors.
            presenter.Handle(context.Errors.UnderlyingErrorSink, Console.Error);
        }

        return;
    }

    public readonly record struct classificationResult

    private static async Task<ScannedImageBatchClassificationResult> SplitAndClassifyImages(
        IEnumerable<DocumentId> explicitScannedPdfs,
        TaskExecutionContext context,
        BasePathId outputPathId,
        ScannedPdfImageSplitter splitter,
        SplitImagesLoader imagesFailedClassificationLoader,
        IChangedDocumentLoader<> classificationLoader,
        IChangedDocumentWriter<SourceScannedPdfId> resultsWriter,
        ScannedThesisDocumentClassifier imageClassifier)
    {
        var changedScannedImages = await Helper.SelectChangedDocuments(
            context,
            imagesFailedClassificationLoader,
            explicitScannedPdfs,
            DocumentType.ScannedImage);

        var pdfsBatch = new DocumentBatch(changedScannedImages.Ids);
        var splitCommand = new SplitPdfIntoImagesCommand(pdfsBatch, outputPathId);
        // TODO: Do the same, find documents that failed splitting
        var splitResult = await splitter.SplitToImages(context, splitCommand);

        // Here, write other tables (done by IRunWriter currently, which is ok? idk):
        // - runs
        // - dependencies
        // - related documents

        var changeCommands = Helper.GetDocumentChangeCommands(
            context,
            changedScannedImages,
            splitResult.Items.SelectDocumentData(
                x => x.ImageId,
                x => new SourceScannedPdfId(x.SourceDocumentId)),
            EqualityComparer<SourceScannedPdfId>.Default);

        // This should mark dependent documents that have actually changed for real.
        // using the general dependency system.
        // Is it fine though? TODO: Think about all dependency types here.
        await resultsWriter.WriteDocumentChanges(context, changeCommands);



        var classficationIds = await Helper.SelectChangedDocuments(
            context,
            imagesFailedClassificationLoader,
            explicitScannedPdfs,
            DocumentType.ScannedImage);
        var additionalImagesToClassify = await imagesFailedClassificationLoader.Get(context);
        var imagesToClassify = splitResult.Items.MergeSorted(
            additionalImagesToClassify,
            MergeDuplicateBehavior.KeepFirst);
        var classificationResult = await imageClassifier.Classify(context, imagesToClassify);
        return classificationResult;
    }
}

public readonly record struct DocumentData<TAdditionalData>(
    DocumentId Id,
    TAdditionalData Data);
public readonly record struct OptionalDocumentData<TAdditionalData>(
    DocumentId Id,
    TAdditionalData? Data,
    bool HasData);

public readonly record struct SelectChangedDocumentsResult<TAdditionalData>(
    // Ordered by document id
    IEnumerable<DocumentId> Ids,
    // Ordered by document id
    // The ids here are guaranteed to be in Ids as well
    IEnumerable<DocumentData<TAdditionalData>> ExistingDocumentsData)
{
    public readonly IEnumerable<OptionalDocumentData<TAdditionalData>> AllDocuments()
    {
        using var idE = Ids.GetEnumerator();
        using var dataE = ExistingDocumentsData.GetEnumerator().RememberIsDone();
        dataE.MoveNext();

        while (idE.MoveNext())
        {
            var id = idE.Current;
            TAdditionalData? data = default;
            bool hasData = false;
            if (!dataE.IsDone)
            {
                var c = dataE.Current;
                if (c.Id == id)
                {
                    data = c.Data;
                    hasData = true;
                    dataE.MoveNext();
                }
            }
            yield return new(id, data, hasData);
        }
        Debug.Assert(dataE.IsDone);
    }
}

public interface IChangedDocumentLoader<TAdditionalData>
{
    public ValueTask<SelectChangedDocumentsResult<TAdditionalData>> GetChangedDocuments(
        TaskExecutionContext context,
        IEnumerable<DocumentId> idsToInclude);
}

public interface IChangedDocumentWriter<T>
{
    public ValueTask WriteDocumentChanges(
        TaskExecutionContext context,
        IEnumerable<DocumentCommand<T>> command);
}

public static class Helper
{
    public static async Task<SelectChangedDocumentsResult<TAdditionalData>> 
        SelectChangedDocuments<TAdditionalData>(

        TaskExecutionContext context,
        IChangedDocumentLoader<TAdditionalData> loader,
        IEnumerable<DocumentId> explicitlyChanged,
        DocumentType documentType)

    {
        var mergeHelper = new MergeHelper<DocumentId>();
        mergeHelper.Add(explicitlyChanged);

        IEnumerable<DocumentId> KeepThisType(IEnumerable<DocumentId> input)
        {
            var db = context.Documents;
            return input.Where(x => db.Get(x).DocumentType == documentType);
        }

        DocumentId[] forceRebuild = [];
        mergeHelper.Add(KeepThisType(forceRebuild));

        DocumentId[] needsReassignmentBecauseOfDependencyChange = [];
        mergeHelper.Add(KeepThisType(needsReassignmentBecauseOfDependencyChange));

        // We still need to know if those documents will actually change.
        // So we need to load that as well.
        var changedDocuments = await loader.GetChangedDocuments(context, mergeHelper.Values);
        mergeHelper.Add(changedDocuments.Ids);

        return new(
            mergeHelper.Values,
            changedDocuments.ExistingDocumentsData);
    }

    // TODO: put on a builder so the output can be typed
    public static IEnumerable<DocumentData<TResult>> SelectDocumentData<TSource, TResult>(
        this IEnumerable<TSource> input,
        Func<TSource, DocumentId> idSelector,
        Func<TSource, TResult> dataSelector)
    {
        return input.Select(x =>
        {
            var id = idSelector(x);
            var data = dataSelector(x);
            return new DocumentData<TResult>(id, data);
        });
    }

    internal static IEnumerable<DocumentCommand<T>> GetDocumentChangeCommands<T>(
        TaskExecutionContext context,
        SelectChangedDocumentsResult<T> existingData,
        IEnumerable<DocumentData<T>> newData,
        IEqualityComparer<T> comparer)
    {
        _ = context;
        using var existingE = existingData.AllDocuments().GetEnumerator().RememberIsDone();
        using var newE = newData.GetEnumerator().RememberIsDone();

        while (true)
        {
            if (existingE.IsDone && newE.IsDone)
            {
                yield break;
            }
            if (existingE.IsDone)
            {
                var n = newE.Current;
                yield return new(
                    Document: n.Id,
                    OldData: default,
                    NewData: n.Data,
                    Type: DocumentCommandType.Create);
                newE.MoveNext();
                continue;
            }
            if (newE.IsDone)
            {
                var e = existingE.Current;
                yield return new(
                    Document: e.Id,
                    OldData: e.Data,
                    NewData: default,
                    Type: DocumentCommandType.Keep);
                existingE.MoveNext();
                continue;
            }

            {
                var e = existingE.Current;
                var n = newE.Current;
                if (comparer.Equals(e.Data, n.Data))
                {
                    yield return new(
                        Document: e.Id,
                        OldData: e.Data,
                        NewData: n.Data,
                        Type: DocumentCommandType.Replace);
                }
            }
        }
    }
}

// TODO: Maybe add an updated fields mask
public readonly record struct DocumentCommand<T>(
    DocumentId Document,
    T? OldData,
    T? NewData,
    DocumentCommandType Type);

public enum DocumentCommandType
{
    Create,
    Replace,
    Keep,
}


public struct MergeHelper<T>() where T : IComparable<T>
{
    public IEnumerable<T> Values = Array.Empty<T>();

    public void Add(
        IEnumerable<T> items,
        MergeDuplicateBehavior duplicateBehavior = MergeDuplicateBehavior.KeepFirst)
    {
        Values = Values.MergeSorted(items, duplicateBehavior);
    }
}


sealed class SplitPdfPagesArguments : IArgumentModel
{
    [Option("ScanPaths")]
    public required List<string> ScansPaths { get; set; }

    [Option("OutputDir")]
    public required string OutputDir { get; set; }
}

sealed class ClassifyDocumentsArguments : IArgumentModel
{
    [Option("ScannedImagesPath")]
    public required string ScannedImagesPath { get; set; }
}

public sealed class StudentNameRemapper : INameRemapper
{
    public ScheduleLib.Parsing.Name RemapName(ScheduleLib.Parsing.Name name)
    {
        if (name.FirstName[0] == "Prenume" 
                && name.FirstName[1] == null
                && name.LastName[0] == "NumeVechi"
                && name.LastName[1] == null)
        {
            name = name.Copy();

            var t = name.LastName;
            t[0] = "NumeNou";
            name.LastName = t;
        }
        return name;
    }
}

public static class KnownExecutionEvents
{
    public static ExecutionEventKey<DocumentId> ScannedPdfProcessed => new("ScannedPdfProcessed");
    public static ExecutionEventKey<(DocumentId Source, DocumentId Image)> ImageGenerated => new("ImageGenerated");
    public static ExecutionEventKey<(LocalStudentId Source, DocumentId Image)> StudentMatched => new("StudentMatched");
    public static ExecutionEventKey<DocumentId> PackageCreated => new("PackageCreated");
    public static ExecutionEventKey<DocumentId> PackageSkipped => new("PackageSkipped");
    public static ExecutionEventKey<string> ParsedThesisWorkbook => new("ParsedThesisWorkbook");

    // Add more things here.
}

public enum UnmatchedDocumentReason
{
}


