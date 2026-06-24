using CommandDotNet;
using Common;
using DocumentDatabase;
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
        ScannedPdfImageSplitter pdfSplitter,
        ScannedThesisDocumentClassifier imageClassifier,
        ThesisToDocumentAssigner assignerFactory,
        PackageWriter packageWriter)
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
                DocumentType.ZipPackage,
            ]);
        var scannedImagesOutputId = context.FindOutputPath(BasePathTag.ScannedImage);
        var packageOutputId = context.FindOutputPath(BasePathTag.ZipPackage);
        await context.Flush();

        // {
        //     var dirty = context.DataSet<DirtyDocumentsDb>();
        //     var thesisRelations = context.DataSet<>();
        //     var pdfs = context.Documents.GetDocumentsWithType([DocumentType.ScannedPdf])
        //         .Where(x => dirty.GetDirty(x.Id))
        //         .
        // }
        {
            var pdfs = imported[DocumentType.ScannedPdf].NewOrUpdated;
            var pdfsBatch = new DocumentBatch(pdfs);
            var splitCommand = new SplitPdfIntoImagesCommand(pdfsBatch, scannedImagesOutputId);
            var splitResult = await pdfSplitter.SplitToImages(context, splitCommand);
            var classificationResult = await imageClassifier.Classify(context, splitResult.Items);
            context.RegisterRunResult(splitResult);
            context.RegisterRunResult(classificationResult);
            await context.Flush();
        }
        {
            var thesisPdfs = imported[DocumentType.ThesisPdf].NewOrUpdated;
            ThesisToDocumentAssigner assignerFactory,

        }



        // 1. Ignore old document that have been overtaken
        // 2. Find old documents and files they produced
        // 3. Remove dependencies on old documents, add dependency on new document
        // 4. Only consider last matching.

        // Must exclude documents with classification errors.
        var thesisPdfs = await GetThesisPdfInfos(
            context,
            new(thesisPdfIds));
        context.DataService<ThesisClassificationRepo>().Add(thesisPdf);

        // Load student data for future assignment.
        var assigner = assignerFactory.Load(context);
        // ThesisPdf -> Thesis
        var assignedTheses = assigner.Assign(thesisPdfs);
        // ScannedImage -> Thesis
        var assignedImages = assigner.Assign(classifiedImages);

        var packagesBuilder = PackageCollection.CreateBuilder(context);
        packagesBuilder.AddThesisPdfs(assignedTheses);
        packagesBuilder.AddScannedImages(assignedImages);
        // Incomplete packages are not output.
        var packages = packagesBuilder.Build();

        // In the end, we end up with only clean packages that have all documents without errors output.
        var packageResults = await packageWriter.WritePackages(
            context,
            packages: packages,
            outputBasePathId: packageOutputId);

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

    private static async ValueTask<List<ClassifiedThesisPdfInfo>> GetThesisPdfInfos(
        TaskExecutionContext context,
        DocumentBatch thesisPdfIds)
    {
        var result = new List<ClassifiedThesisPdfInfo>();
        foreach (var docId in thesisPdfIds)
        {
            var doc = context.Documents.Get(docId);
            TitlePages titlePages;
            {
                using var fileStream = doc.OpenReadStream();
                titlePages = await ThesisTitlePageReader.ReadTitlePages(fileStream);
            }
            result.Add(new(
                DocumentId: docId,
                TitlePages: titlePages));
        }

        return result;
    }

    public async Task SplitPdfPagesIntoImages(
        TaskExecutionContext context,
        SplitPdfPagesArguments args,
        ScannedPdfImageSplitter splitter)
    {
        var scannedPdfIds = context.ImportRecursive(
            inputPaths: args.ScansPaths,
            basePathTag: BasePathTag.ScannedPdf,
            format: DocumentFormat1.Pdf);
        var outputDirId = context.Documents.EnsureOutputBasePath(
            path: args.OutputDir,
            tag: BasePathTag.ScannedImage,
            clean: true);
        await splitter.SplitToImages(
            context,
            scannedPdfIds: new(scannedPdfIds),
            outputBasePathId: outputDirId);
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


