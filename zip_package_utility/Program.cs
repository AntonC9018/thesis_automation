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
using ScheduleLib.Helper.Parsing;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;
using ThesisReview.Common;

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

        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
        var relatedDocuments = scope.ServiceProvider.GetRequiredService<RelatedDocuments>();
        var importService = scope.ServiceProvider.GetRequiredService<DocumentImportService>();
        var outputBasePathService = scope.ServiceProvider.GetRequiredService<OutputBasePathService>();
        var splitter = scope.ServiceProvider.GetRequiredService<ScannedPdfImageSplitter>();
        var documentThesisLookup = scope.ServiceProvider.GetRequiredService<DocumentThesisLookup>();

        var thesisPdfs = importService.ImportRecursive(packArgs.ThesisPdfPaths, BasePathTag.ThesisPdf);
        foreach (var thesisPdf in thesisPdfs)
        {
            Console.WriteLine($"Imported thesis PDF: {db.Get(thesisPdf).FullPath}");
        }

        var scannedPdfIds = importService.ImportRecursive(packArgs.ScannedPdfPaths, BasePathTag.ScannedPdf);
        summary.ScannedPdfsProcessed = scannedPdfIds.Count;
        foreach (var scannedPdf in scannedPdfIds)
        {
            Console.WriteLine($"Imported scanned PDF: {db.Get(scannedPdf).FullPath}");
        }

        var thesesList = await ParseLicentaTheses();
        var workbook = ThesisWorkbookDomain.Create(thesesList.Items);
        Console.WriteLine(
            $"Parsed thesis workbook: {workbook.Students.Count} students, " +
            $"{workbook.Theses.Count} theses from {packArgs.ThesisExcelPath}");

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

        var classifiedThesisPdfs = ClassifyThesisPdfs(new(thesisPdfs), db);
        var assignments = new ThesisDocumentAssignments();
        var workbookMatcher = StudentNameMatcher.CreateWorkbookMatcher(workbook.Students);
        var studentNameRemapper = scope.ServiceProvider.GetRequiredKeyedService<INameRemapper>(NameMappingKeys.Student);
        ReconcileStudentNamesAndAssignThesisDocuments(
            classifiedThesisPdfs: classifiedThesisPdfs,
            workbook: workbook,
            assignments: assignments,
            workbookMatcher: workbookMatcher,
            studentNameRemapper: studentNameRemapper,
            documentThesisLookup: documentThesisLookup,
            db: db,
            summary: summary);

        var packageMatcher = StudentNameMatcher.CreatePackageMatcher(workbook.Students);
        var assignmentService = scope.ServiceProvider.GetRequiredService<ClassifiedPageStudentAssignmentService>();
        assignmentService.AssignClassifiedPagesToTheses(
            classifiedPages: classified,
            students: workbook.Students,
            theses: workbook.Theses,
            assignments: assignments,
            packageMatcher: packageMatcher,
            summary: summary);

        var packages = PackageCollection.Create(assignments);
        var packageOutputBasePathId = outputBasePathService.EnsureOutputBasePath(
            path: packArgs.OutputDir,
            tag: BasePathTag.ZipPackage,
            clean: false);
        var packageWriter = scope.ServiceProvider.GetRequiredService<PackageWriter>();
        var packageResults = await packageWriter.WritePackages(
            workbook: workbook,
            packages: packages,
            outputBasePathId: packageOutputBasePathId,
            cancellationToken: cancellationToken);
        foreach (var packageResult in packageResults)
        {
            var package = packages[packageResult.PackageId];
            var thesis = workbook.Theses[package.ThesisId];
            var student = workbook.Students[thesis.StudentId];
            if (packageResult.SkipReason is not null)
            {
                summary.SkippedPackages++;
                Console.WriteLine(
                    $"Package skipped: '{student.DisplayName}': {packageResult.SkipReason}");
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

    private static IReadOnlyList<ClassifiedThesisPdfInfo> ClassifyThesisPdfs(
        DocumentIdsParameter thesisPdfIds,
        IDocumentDb db)
    {
        var result = new List<ClassifiedThesisPdfInfo>();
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
            result.Add(new(
                DocumentId: docId,
                TitlePages: titlePages));
        }

        return result;
    }

    private static void ReconcileStudentNamesAndAssignThesisDocuments(
        IReadOnlyList<ClassifiedThesisPdfInfo> classifiedThesisPdfs,
        ThesisWorkbookDomain workbook,
        ThesisDocumentAssignments assignments,
        StudentNameMatcher workbookMatcher,
        INameRemapper studentNameRemapper,
        DocumentThesisLookup documentThesisLookup,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var classifiedThesisPdf in classifiedThesisPdfs)
        {
            var doc = db.Get(classifiedThesisPdf.DocumentId);
            var romanianTitlePage = classifiedThesisPdf.TitlePages[WrittenThesisLanguage.Ro];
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

            var reconciledAuthorForWorkbookMatch = ReconcileStudentNameForMatch(
                rawName: authorForWorkbookMatch,
                studentNameRemapper: studentNameRemapper);
            var match = workbookMatcher.Match(
                rawName: reconciledAuthorForWorkbookMatch,
                scope: NameMatchScope.WorkbookLatin);
            if (!match.HasValue)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; {match.Reason}");
                continue;
            }

            if (!workbook.Theses.TryGetSingleByStudent(match.StudentId, out var thesisId))
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                var thesisCount = workbook.Theses.FindByStudent(match.StudentId).Count;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; " +
                    $"matched student has {thesisCount} theses.");
                continue;
            }

            var student = workbook.Students[match.StudentId];
            if (assignments.TryGetOriginalThesisPdf(thesisId, out var existing)
                && existing.DocumentId != classifiedThesisPdf.DocumentId)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; " +
                    $"thesis for student '{student.DisplayName}' already has thesis PDF {db.Get(existing.DocumentId).FilePath}.");
                continue;
            }

            assignments.AssignOriginalThesisPdf(
                thesisId: thesisId,
                info: classifiedThesisPdf);
            documentThesisLookup.Set(
                documentId: classifiedThesisPdf.DocumentId,
                thesisId: thesisId);
            student.AddAliasesFromTitlePages(classifiedThesisPdf.TitlePages);
            Console.WriteLine(
                $"Student match result: thesis PDF {doc.FilePath}: " +
                $"matched '{FormatMatchedAuthor(authorForWorkbookMatch, reconciledAuthorForWorkbookMatch)}' -> '{student.DisplayName}' " +
                $"score={match.Score:0.##}");
        }
    }

    private static string ReconcileStudentNameForMatch(
        string rawName,
        INameRemapper studentNameRemapper)
    {
        var parser = new Parser(rawName);
        var parsedName = NameHelper.TryParseName(ref parser);
        if (parsedName is null)
        {
            return rawName;
        }

        parser.SkipWhitespace();
        if (!parser.IsEmpty)
        {
            return rawName;
        }

        return studentNameRemapper.RemapName(parsedName).ToString();
    }

    private static string FormatMatchedAuthor(
        string author,
        string reconciledAuthor)
    {
        return author == reconciledAuthor
            ? author
            : $"{author} -> {reconciledAuthor}";
    }

    private static string FormatTitlePageAuthors(TitlePages pages)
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
