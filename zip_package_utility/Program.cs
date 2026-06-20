using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using CommandDotNet;
using DocumentDatabase;
using FmiWebsiteInterop.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScheduleLib;
using ScheduleLib.Core.Services;
using ScheduleLib.Theses.Parsing;
using ThesisReview;
using ThesisReview.Common;
using UglyToad.PdfPig;

sealed class Program
{
    public static int Main(string[] args)
    {
        return new AppRunner<Program>().Run(args);
    }

    private static ServiceProvider CreateServiceProvider(Action<IServiceCollection>? configure = null)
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
        
        configure?.Invoke(services);
        var sp = services.BuildServiceProvider(validateScopes: true);
        return sp;
    }

    public async Task PackUpZips(
        PackUpZipsArguments packArgs,
        CancellationToken cancellationToken)
    {
        await using var sp = CreateServiceProvider(services =>
        {
            services.Configure<ScannedThesisDocumentsRecognizerSettings>(opts =>
            {
                if (packArgs.TesseractDataPath != null)
                {
                    opts.TesseractTrainedModelsDataPath = packArgs.TesseractDataPath;
                }
            });
        });
        await using var scope = sp.CreateAsyncScope();
        var summary = new PackUpZipsSummary();
        using var runTempDir = TempDirectory.Create(
            Path.Combine(
                Path.GetTempPath(),
                "zip_package_utility",
                $"{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"));

        Console.WriteLine($"Run temp directory: {runTempDir}");

        var thesesList = await ParseLicentaTheses();


        var packages = ScannedThesisDocumentsPackageCollection.Create(thesesList.Items);
        Console.WriteLine($"Parsed thesis workbook: {packages.Count} students from {packArgs.ThesisExcelPath}");

        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
        var relatedDocuments = scope.ServiceProvider.GetRequiredService<RelatedDocuments>();
        var importService = scope.ServiceProvider.GetRequiredService<DocumentImportService>();
        var outputBasePathService = scope.ServiceProvider.GetRequiredService<OutputBasePathService>();
        var splitter = scope.ServiceProvider.GetRequiredService<ScannedPdfImageSplitter>();

        var thesisPdfs = importService.ImportRecursive(packArgs.ThesisPdfPaths, BasePathTag.ThesisPdf);
        foreach (var thesisPdf in thesisPdfs)
        {
            Console.WriteLine($"Imported thesis PDF: {db.Get(thesisPdf).FullPath}");
        }
        var workbookMatcher = StudentNameMatcher.CreateWorkbookMatcher(packages);
        ParseAndMatchThesisPdfs(new(thesisPdfs), packages, workbookMatcher, db, summary);

        var scannedPdfIds = importService.ImportRecursive(packArgs.ScannedPdfPaths, BasePathTag.ScannedPdf);
        summary.ScannedPdfsProcessed = scannedPdfIds.Count;
        foreach (var scannedPdf in scannedPdfIds)
        {
            Console.WriteLine($"Imported scanned PDF: {db.Get(scannedPdf).FullPath}");
        }

        var scannedPngBasePathId = outputBasePathService.EnsureOutputBasePath(
            packArgs.ScannedPngsPath,
            tag: BasePathTag.ScannedPng,
            clean: false);
        var splitImageIds = await splitter.SplitToImages(
            scannedPdfIds: new(scannedPdfIds),
            outputBasePathId: scannedPngBasePathId,
            cancellationToken: cancellationToken);
        summary.GeneratedImages = splitImageIds.Count;

        var classifier = scope.ServiceProvider.GetRequiredService<ScannedThesisDocumentClassifier>();
        var classified = (await classifier.Classify(
                new(splitImageIds),
                cancellationToken))
            .Select(x => new ClassifiedPageInfo(
                ImageId: x.Id,
                Classification: x.Classification))
            .ToList();

        foreach (var page in classified)
        {
            var source = relatedDocuments.FindScannedSourcePdf(page.ImageId);
            var sourceText = source.TryGetValue(out var sourceId)
                ? db.Get(sourceId).FilePath.Value
                : "<unknown source>";
            Console.WriteLine(
                "OCR classification result: " +
                $"{sourceText}: " +
                $"type={page.Classification.Type}, " +
                $"language={page.Classification.DocumentLanguage}, " +
                $"student='{page.Classification.StudentName ?? ""}', " +
                $"title='{page.Classification.ThesisTitle ?? ""}'");
        }

        var packageMatcher = StudentNameMatcher.CreatePackageMatcher(packages);
        var assignmentService = scope.ServiceProvider.GetRequiredService<ClassifiedPageStudentAssignmentService>();
        assignmentService.AssignClassifiedPagesToStudents(
            classifiedPages: classified,
            students: packages,
            packageMatcher: packageMatcher,
            summary: summary);

        var packageOutputBasePathId = outputBasePathService.EnsureOutputBasePath(
            path: packArgs.OutputDir,
            tag: BasePathTag.ZipPackage,
            clean: false);
        var packageWriter = scope.ServiceProvider.GetRequiredService<StudentPackageWriter>();
        var packageResults = await packageWriter.WritePackages(
            students: packages,
            outputBasePathId: packageOutputBasePathId,
            cancellationToken: cancellationToken);
        foreach (var packageResult in packageResults)
        {
            var student = packages[packageResult.StudentId];
            if (packageResult.SkipReason is not null)
            {
                summary.SkippedPackages++;
                Console.WriteLine(
                    $"Package skipped: '{student.StudentDisplayName}': {packageResult.SkipReason}");
                continue;
            }

            summary.PackagesCreated++;
            Console.WriteLine($"Package created: {db.Get(packageResult.PackageDocumentId.Id).FullPath}");
        }

        PrintSummary(summary);
        return;

        async Task<ThesisList> ParseLicentaTheses()
        {
            var thesisFileParser = scope.ServiceProvider.GetRequiredService<ThesisListParser>();
            await using var thesisFile = new FileStream(
                packArgs.ThesisExcelPath, 
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            var thesesList = thesisFileParser.Parse(thesisFile, ThesisType.Licenta);
            return thesesList;
        }
    }

    public async Task ClassifyDocuments(
        ClassifyDocumentsArguments args,
        CancellationToken cancellationToken)
    {
        await using var sp = CreateServiceProvider(services =>
        {
            services.Configure<ScannedThesisDocumentsRecognizerSettings>(opts =>
            {
                if (args.TesseractDataPath != null)
                {
                    opts.TesseractTrainedModelsDataPath = args.TesseractDataPath;
                }
            });
        });
        await using var scope = sp.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
        var importService = scope.ServiceProvider.GetRequiredService<DocumentImportService>();
        var ids = importService.ImportScannedPngDirectory(Path.GetFullPath(args.ScannedImagesPath));

        var classifier = scope.ServiceProvider.GetRequiredService<ScannedThesisDocumentClassifier>();

        var results = await classifier.Classify(new(ids), cancellationToken);
        var resultsDict = results.ToDictionary(x =>
        {
            var it = db.Get(x.Id);
            return it.FilePath.Value;
        }, x => x.Classification);

        var options = new JsonSerializerOptions()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        };
        options.Converters.Add(new JsonStringEnumConverter());
        var serialized = JsonSerializer.Serialize(resultsDict, options: options);
        Console.WriteLine(serialized);
    }

    private static void ParseAndMatchThesisPdfs(
        DocumentIdsParameter thesisPdfIds,
        ScannedThesisDocumentsPackageCollection students,
        StudentNameMatcher workbookMatcher,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var docId in thesisPdfIds)
        {
            var doc = db.Get(docId);
            TitlePages titlePages;
            {
                using var fileStream = doc.OpenReadStream();
                titlePages = ThesisTitlePageReader.ReadTitlePages(fileStream);
            }

            Console.WriteLine(
                $"Parsed thesis author names: {doc.FilePath}: {FormatTitlePageAuthors(titlePages)}");

            var romanianTitlePage = titlePages[WrittenThesisLanguage.Ro];
            if (romanianTitlePage is null)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                summary.OriginalThesisPdfsMissingRomanianTitlePage++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; Romanian title page was not found.");
                continue;
            }

            var authorForWorkbookMatch = romanianTitlePage.Author;

            if (string.IsNullOrWhiteSpace(authorForWorkbookMatch))
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; no Latin author was parsed.");
                continue;
            }

            var match = workbookMatcher.Match(
                rawName: authorForWorkbookMatch,
                scope: NameMatchScope.WorkbookLatin);
            if (!match.HasValue)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; {match.Reason}");
                continue;
            }

            var student = students[match.StudentId];
            if (student.OriginalThesisPdfId.TryGetValue(out var existingPdfId)
                && existingPdfId != docId)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; " +
                    $"student '{student.StudentDisplayName}' already has thesis PDF {db.Get(existingPdfId).FilePath}.");
                continue;
            }

            student.OriginalThesisPdfId = docId;
            student.OriginalTitlePages.CopyFrom(titlePages);
            student.AddAliasesFromTitlePages(titlePages);
            Console.WriteLine(
                $"Student match result: thesis PDF {doc.FilePath}: " +
                $"matched '{authorForWorkbookMatch}' -> '{student.StudentDisplayName}' " +
                $"score={match.Score:0.##}");
        }

        static string FormatTitlePageAuthors(TitlePages pages)
        {
            var values = new List<string>(capacity: 2);
            Add(WrittenThesisLanguage.Ro);
            Add(WrittenThesisLanguage.Ru);

            return values.Count == 0 ? "<none>" : string.Join("; ", values);

            void Add(WrittenThesisLanguage language)
            {
                var page = pages[language];
                if (page is null)
                {
                    return;
                }

                values.Add($"{language}: author='{page.Author ?? ""}', title='{page.Title ?? ""}'");
            }
        }
    }

    private static void PrintSummary(PackUpZipsSummary summary)
    {
        Console.WriteLine("Summary:");
        Console.WriteLine($"  scanned PDFs processed: {summary.ScannedPdfsProcessed}");
        Console.WriteLine($"  generated images: {summary.GeneratedImages}");
        Console.WriteLine($"  matched students: {summary.MatchedStudentIndices.Count}");
        Console.WriteLine($"  packages created: {summary.PackagesCreated}");
        Console.WriteLine($"  skipped packages: {summary.SkippedPackages}");
        Console.WriteLine($"  unmatched/ambiguous documents: {summary.UnmatchedOrAmbiguousDocuments}");
        Console.WriteLine($"  missing Romanian original title pages: {summary.OriginalThesisPdfsMissingRomanianTitlePage}");
    }

    public async Task SplitPdfPagesIntoImages(
        SplitPdfPagesArguments args,
        CancellationToken cancellationToken)
    {
        await using var sp = CreateServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        var importService = scope.ServiceProvider.GetRequiredService<DocumentImportService>();
        var outputBasePathService = scope.ServiceProvider.GetRequiredService<OutputBasePathService>();
        var splitter = scope.ServiceProvider.GetRequiredService<ScannedPdfImageSplitter>();

        var scannedPdfIds = importService.ImportRecursive(
            inputPaths: args.ScansPaths,
            basePathTag: BasePathTag.ScannedPdf,
            format: DocumentFormat1.Pdf);
        var outputDirId = outputBasePathService.EnsureOutputBasePath(
            path: args.OutputDir,
            tag: BasePathTag.ScannedPng,
            clean: true);
        await splitter.SplitToImages(
            scannedPdfIds: new(scannedPdfIds),
            outputBasePathId: outputDirId,
            cancellationToken: cancellationToken);
    }
}

public readonly record struct ClassifiedPageInfo(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

public sealed class PackUpZipsSummary
{
    public int ScannedPdfsProcessed;
    public int GeneratedImages;
    public readonly HashSet<LocalStudentId> MatchedStudentIndices = [];
    public int PackagesCreated;
    public int SkippedPackages;
    public int UnmatchedOrAmbiguousDocuments;
    public int OriginalThesisPdfsMissingRomanianTitlePage;
}

sealed class Arguments : IArgumentModel
{
    [Option("ScanPaths")]
    public required List<string> ScansPaths { get; set; }

    [Option("ThesisPdfPaths")]
    public required List<string> ThesisPdfPaths { get; set; }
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

    [Option("TessData")]
    public string? TesseractDataPath { get; set; }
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

    [Option("TessData")]
    public string? TesseractDataPath { get; set; }
}

public readonly record struct TempDirectory(string Path) : IDisposable
{
    public override string ToString() => Path;
    public static implicit operator string(TempDirectory self) => self.Path;
    public static TempDirectory Create(string path)
    {
        Directory.CreateDirectory(path);
        return new(path);
    }
    public void Dispose()
    {
        Directory.Delete(Path);
    }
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
