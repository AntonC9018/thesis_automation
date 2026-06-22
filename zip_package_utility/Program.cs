using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using CommandDotNet;
using Common;
using DocumentDatabase;
using FmiWebsiteInterop.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ScheduleLib;
using ScheduleLib.Core.Services;
using ScheduleLib.Helper.Parsing;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;
using ThesisReview.Cli;
using ThesisReview.Common;

using var sp = CliApp.CreateServiceProvider(services =>
{
    services.AddSingleton<CliDependencyResolver>();
    services.ConfigureOptions<ApplyGlobalSettingsOverrides>();
    services.AddAmbient<BaseExecutionContext>(ServiceLifetime.Scoped);
    services.AddAmbient<TaskExecutionContext>(ServiceLifetime.Scoped);
});

var builder = new AppRunner<Program>();
var runner = builder.UseDependencyResolver(sp.GetRequiredService<CliDependencyResolver>());
return await runner.RunAsync();

internal static class ExecutionHelper
{
    public static ServiceProvider CreateServiceProvider(
        Action<IServiceCollection>? configure = null)
    {
        var cbuilder = new ConfigurationBuilder();
        cbuilder.SetBasePath(AppContext.BaseDirectory);
        cbuilder.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
        var configuration = cbuilder.Build();
        
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        Registration.Register(services);
        services
            .AddOptions<ScannedThesisDocumentsRecognizerSettings>()
            .BindConfiguration("ScannedThesisImages");
        ItUsmWebsiteApi.Register(services);
        ThesisListParser.Register(services);
        services.AddKeyedSingleton<INameRemapper, DoNothingNameRemapper>(NameMappingKeys.Teacher);
        services.AddKeyedSingleton<INameRemapper, StudentNameRemapper>(NameMappingKeys.Student);

        services
            .AddOptions<ErrorSettings>()
            .Configure(opts =>
            {
                opts.NonCritical.Add(typeof(AmbiguousDocumentError));
            });
        
        configure?.Invoke(services);
        var sp = services.BuildServiceProvider(validateScopes: true);
        return sp;
    }

    public static BaseExecutionContext CreateBaseExecutionContext(
        IServiceProvider sp,
        CancellationToken cancellationToken)
    {
        var history = ActivatorUtilities.CreateInstance<ExecutionEventsHistory>(sp, []);
        var errorSink = new ErrorSink();
        var errorAdder = sp.GetRequiredService<ErrorAdder>();
        return new()
        {
            CancellationToken = cancellationToken,
            Errors = new()
            {
                Adder = errorAdder,
                UnderlyingErrorSink = errorSink,
            },
            Events = new()
            {
                Adder = history,
                History = history,
            },
        };
    }

    public static async ValueTask<TaskExecutionContext> CreateTaskExecutionContext(
        BaseExecutionContext context,
        IServiceProvider sp,
        string thesisExcelPath)
    {
        var thesesList = await ParseLicentaTheses();
        var workbook = ThesisWorkbookDomain.Create(thesesList.Items);
        context.Events.Add(
            KnownExecutionEvents.ParsedThesisWorkbook,
            thesisExcelPath);

        return new()
        {
            Base = context,
            Documents = sp.GetRequiredService<UniquePathDocumentDb>(),
            Uni = workbook,
            ServiceProvider = sp,
        };

        async Task<ThesisList> ParseLicentaTheses()
        {
            var thesisFileParser = sp.GetRequiredService<ThesisListParser>();
            await using var thesisFile = new FileStream(
                thesisExcelPath, 
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            var thesesList = thesisFileParser.Parse(thesisFile, ThesisType.Licenta);
            return thesesList;
        }
    }
}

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
        var taskExecutionContext = await ExecutionHelper.CreateTaskExecutionContext(baseContext, di, thesesPath);
        di.SetAmbient(taskExecutionContext);

        var ret = await next();
        return ret;
    }

    public async Task PackUpZips(
        TaskExecutionContext context,
        PackUpZipsArguments packArgs,
        ScannedPdfImageSplitter pdfToImageSplitter,
        ScannedThesisDocumentClassifier imageClassifier,
        ThesisToDocumentAssignmentHandler assignmentHandler,
        PackageWriter packageWriter)
    {
        var thesisPdfIds = context.ImportRecursive(
            packArgs.ThesisPdfPaths,
            BasePathTag.ThesisPdf);
        var scannedPdfs = context.ImportRecursive(
            packArgs.ScannedPdfPaths,
            BasePathTag.ScannedPdf);
        var scannedImagesBasePathId = context.Documents.EnsureOutputBasePath(
            packArgs.ScannedPngsPath,
            tag: BasePathTag.ScannedImage,
            clean: false);
        var packageOutputBasePathId = context.Documents.EnsureOutputBasePath(
            path: packArgs.OutputDir,
            tag: BasePathTag.ZipPackage,
            clean: false);

        // Must exclude documents with errors.
        var splitImages = await pdfToImageSplitter.SplitToImages(
            context,
            new(scannedPdfs),
            scannedImagesBasePathId);

        // Must exclude documents with classification errors.
        var classifiedImages = await imageClassifier.Classify(
            context,
            splitImages);

        // Must exclude documents with classification errors.
        var thesisPdfs = await GetThesisPdfInfos(
            context,
            new(thesisPdfIds));

        // Load student data for future assignment.
        var assignments = assignmentHandler.Load(context);
        // ThesisPdf -> Thesis
        var assignedTheses = assignmentHandler.Assign(context, thesisPdfs);
        // ScannedImage -> Thesis
        var assignedImages = assignmentHandler.Assign(context, classifiedImages);

        var packagesBuilder = new PackagesBuilder(context);
        packagesBuilder.Add(assignedTheses);
        packagesBuilder.Add(assignedImages);
        // Incomplete packages are not output.
        var packages = packagesBuilder.Build();

        var packageResults = await packageWriter.WritePackages(
            context,
            packages: packages,
            outputBasePathId: packageOutputBasePathId);
        return;
    }

    private static async ValueTask<List<ClassifiedThesisPdfInfo>> GetThesisPdfInfos(
        TaskExecutionContext context,
        DocumentIdsParameter thesisPdfIds)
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

sealed class PackUpZipsArguments : IArgumentModel
{
    [Option("ThesisPdfPaths")]
    public required List<string> ThesisPdfPaths { get; set; }

    [Option("ScannedPdfPaths")]
    public required List<string> ScannedPdfPaths { get; set; }

    [Option("ScannedPngPaths")]
    public required string ScannedPngsPath { get; set; }

    [Option("OutputDir")]
    public required string OutputDir { get; set; }

    [Option("ThesisExcelPath")]
    public required string ThesisExcelPath { get; set; }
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


