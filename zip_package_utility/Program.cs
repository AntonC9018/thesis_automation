using System.Diagnostics;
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
using ScheduleLib.Helper;
using ScheduleLib.Theses.Parsing;
using SimpleName;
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
        ZipPackageUtilityServices.Register(services);
        services
            .AddOptions<ScannedThesisDocumentsRecognizerSettings>()
            .BindConfiguration("ScannedThesisImages");
        ItUsmWebsiteApi.Register(services);
        ThesisListParser.Register(services);
        services.AddKeyedSingleton<INameRemapper, NothingNameRemapper>(NameMappingKeys.Teacher);
        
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


        var students = StudentPackageCollection.Create(thesesList.Items);
        Console.WriteLine($"Parsed thesis workbook: {students.Count} students from {packArgs.ThesisExcelPath}");

        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
        var relatedDocuments = scope.ServiceProvider.GetRequiredService<RelatedDocuments>();
        var imageStudentLookup = scope.ServiceProvider.GetRequiredService<ImageStudentLookup>();
        var importService = scope.ServiceProvider.GetRequiredService<DocumentImportService>();
        var outputBasePathService = scope.ServiceProvider.GetRequiredService<OutputBasePathService>();
        var splitter = scope.ServiceProvider.GetRequiredService<ScannedPdfImageSplitter>();

        var thesisPdfs = importService.ImportRecursive(
            inputPaths: packArgs.ThesisPdfPaths,
            format: DocumentFormat1.Pdf,
            basePathTag: BasePathTag.ThesisPdf);
        foreach (var thesisPdf in thesisPdfs)
        {
            Console.WriteLine($"Imported thesis PDF: {db.Get(thesisPdf).FullPath}");
        }
        var workbookMatcher = StudentNameMatcher.CreateWorkbookMatcher(students);
        ParseAndMatchThesisPdfs(new(thesisPdfs), students, workbookMatcher, db, summary);

        var scannedPdfIds = importService.ImportRecursive(
            inputPaths: packArgs.ScannedPdfPaths,
            format: DocumentFormat1.Pdf,
            basePathTag: BasePathTag.ScannedPdf);
        summary.ScannedPdfsProcessed = scannedPdfIds.Length;
        foreach (var scannedPdf in scannedPdfIds)
        {
            Console.WriteLine($"Imported scanned PDF: {db.Get(scannedPdf).FullPath}");
        }

        var scannedPngBasePathId = outputBasePathService.EnsureOutputBasePath(
            path: packArgs.ScannedPngsPath,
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
            .OrderBy(x => x.ImageId.Value)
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

        var packageMatcher = StudentNameMatcher.CreatePackageMatcher(students);
        AssignClassifiedPagesToStudents(
            classified,
            students,
            packageMatcher,
            relatedDocuments,
            imageStudentLookup,
            db,
            summary);

        var packageOutputBasePathId = outputBasePathService.EnsureOutputBasePath(
            path: packArgs.OutputDir,
            tag: BasePathTag.ZipPackage,
            clean: false);
        var packageWriter = scope.ServiceProvider.GetRequiredService<StudentPackageWriter>();
        var packageResults = await packageWriter.WritePackages(
            students: students,
            outputBasePathId: packageOutputBasePathId,
            cancellationToken: cancellationToken);
        foreach (var packageResult in packageResults)
        {
            var student = students[packageResult.StudentId];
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
        StudentPackageCollection students,
        StudentNameMatcher workbookMatcher,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var docId in thesisPdfIds)
        {
            var doc = db.Get(docId);
            IReadOnlyList<ThesisTitlePageData> titlePages;
            {
                using var fileStream = doc.OpenReadStream();
                titlePages = ThesisTitlePageReader.ReadTitlePages(fileStream);
            }

            Console.WriteLine(
                $"Parsed thesis author names: {doc.FilePath}: {FormatTitlePageAuthors(titlePages)}");

            var authorForWorkbookMatch =
                titlePages.FirstOrDefault(x =>
                    x.Language == ThesisReview.WrittenThesisLanguage.Ro
                    && !string.IsNullOrWhiteSpace(x.Author))?.Author
                ?? titlePages
                    .Select(x => x.Author)
                    .FirstOrDefault(x =>
                        !string.IsNullOrWhiteSpace(x)
                        && !NameNormalizer.ContainsCyrillic(x));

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
            student.OriginalTitlePages.Clear();
            student.OriginalTitlePages.AddRange(titlePages);
            student.AddAliasesFromTitlePages(titlePages);
            Console.WriteLine(
                $"Student match result: thesis PDF {doc.FilePath}: " +
                $"matched '{authorForWorkbookMatch}' -> '{student.StudentDisplayName}' " +
                $"score={match.Score:0.##}");
        }

        static string FormatTitlePageAuthors(IReadOnlyList<ThesisTitlePageData> pages)
        {
            var values = pages
                .Select(x => $"{x.Language}: author='{x.Author ?? ""}', title='{x.Title ?? ""}'")
                .ToArray();
            return values.Length == 0 ? "<none>" : string.Join("; ", values);
        }
    }

    private static void AssignClassifiedPagesToStudents(
        IReadOnlyList<ClassifiedPageInfo> classifiedPages,
        StudentPackageCollection students,
        StudentNameMatcher packageMatcher,
        RelatedDocuments relatedDocuments,
        ImageStudentLookup imageStudentLookup,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var group in classifiedPages.GroupBy(x => relatedDocuments.GroupKey(x.ImageId)))
        {
            var pages = group
                .OrderBy(x => x.ImageId.Value)
                .ToArray();
            var sourcePdf = relatedDocuments.FindScannedSourcePdf(pages[0].ImageId);
            var sourceText = sourcePdf.TryGetValue(out var sourcePdfId)
                ? db.Get(sourcePdfId).FilePath.Value
                : "<unknown scanned PDF>";
            var pageMatches = pages
                .Select(x => new PageStudentMatch(
                    Page: x,
                    Match: MatchClassifiedPage(x, packageMatcher)))
                .ToArray();
            var matchedStudentIds = pageMatches
                .Where(x => x.Match.HasValue)
                .Select(x => x.Match.StudentId)
                .Distinct()
                .ToArray();

            if (matchedStudentIds.Length == 0)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                var reasons = pageMatches
                    .Where(x => !x.Match.HasValue && !string.IsNullOrWhiteSpace(x.Page.Classification.StudentName))
                    .Select(x => $"'{x.Page.Classification.StudentName}': {x.Match.Reason}")
                    .ToArray();
                Console.WriteLine(
                    $"Student match result: scanned PDF {sourceText}: skipped; " +
                    (reasons.Length == 0 ? "no OCR student name was found" : string.Join("; ", reasons)));
                continue;
            }

            if (matchedStudentIds.Length == 1)
            {
                var groupMatch = MatchClassifiedGroup(pages, packageMatcher);
                if (!groupMatch.HasValue)
                {
                    summary.UnmatchedOrAmbiguousDocuments++;
                    Console.WriteLine(
                        $"Student match result: scanned PDF {sourceText}: skipped; {groupMatch.Reason}");
                    continue;
                }

                var studentId = groupMatch.StudentId;
                var student = students[studentId];
                summary.MatchedStudentIndices.Add(studentId);
                Console.WriteLine(
                    $"Student match result: scanned PDF {sourceText}: " +
                    $"matched -> '{student.StudentDisplayName}' score={groupMatch.Score:0.##}");
                AssignPagesInSingleStudentGroup(
                    pages: pages,
                    student: student,
                    studentId: studentId,
                    imageStudentLookup: imageStudentLookup,
                    db: db);
                continue;
            }
            else
            {
                Console.WriteLine(
                    $"Student match result: scanned PDF {sourceText}: " +
                    $"split into {matchedStudentIds.Length} student page groups.");
                AssignPagesInMultiStudentGroup(
                    pageMatches: pageMatches,
                    students: students,
                    imageStudentLookup: imageStudentLookup,
                    db: db,
                    summary: summary);
            }

        }
    }

    private static StudentMatchResult MatchClassifiedPage(
        ClassifiedPageInfo page,
        StudentNameMatcher matcher)
    {
        var studentName = page.Classification.StudentName;
        if (string.IsNullOrWhiteSpace(studentName))
        {
            return StudentMatchResult.NoMatch("no OCR student name was found");
        }

        return matcher.Match(
            rawName: studentName,
            scope: NameNormalizer.ContainsCyrillic(studentName)
                ? NameMatchScope.PackageCyrillic
                : NameMatchScope.PackageLatin);
    }

    private static void AssignPagesInSingleStudentGroup(
        IReadOnlyList<ClassifiedPageInfo> pages,
        ScannedThesisDocumentsZipState student,
        LocalStudentId studentId,
        ImageStudentLookup imageStudentLookup,
        IDocumentDb db)
    {
        foreach (var page in pages)
        {
            AssignPageToStudent(
                page: page,
                student: student,
                studentId: studentId,
                imageStudentLookup: imageStudentLookup,
                db: db);
        }
    }

    private static void AssignPagesInMultiStudentGroup(
        IReadOnlyList<PageStudentMatch> pageMatches,
        StudentPackageCollection students,
        ImageStudentLookup imageStudentLookup,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var pageMatch in pageMatches)
        {
            var page = pageMatch.Page;
            if (!pageMatch.Match.HasValue)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: image {db.Get(page.ImageId).FilePath}: skipped; {pageMatch.Match.Reason}");
                continue;
            }

            var studentId = pageMatch.Match.StudentId;
            var student = students[studentId];
            summary.MatchedStudentIndices.Add(studentId);
            AssignPageToStudent(
                page: page,
                student: student,
                studentId: studentId,
                imageStudentLookup: imageStudentLookup,
                db: db);
        }
    }

    private static void AssignPageToStudent(
        ClassifiedPageInfo page,
        ScannedThesisDocumentsZipState student,
        LocalStudentId studentId,
        ImageStudentLookup imageStudentLookup,
        IDocumentDb db)
    {
        if (!TryMapBucket(page.Classification, out var bucket))
        {
            Console.WriteLine(
                $"Student match result: image {db.Get(page.ImageId).FilePath}: " +
                $"student '{student.StudentDisplayName}' assigned, no package bucket for type={page.Classification.Type}.");
            return;
        }

        student.Buckets[bucket].Add(page);
        imageStudentLookup.Set(page.ImageId, studentId);
    }

    private static StudentMatchResult MatchClassifiedGroup(
        IReadOnlyList<ClassifiedPageInfo> pages,
        StudentNameMatcher matcher)
    {
        var scoreByStudent = new Dictionary<LocalStudentId, double>();
        var reasons = new List<string>();

        foreach (var page in pages)
        {
            var studentName = page.Classification.StudentName;
            if (string.IsNullOrWhiteSpace(studentName))
            {
                continue;
            }

            var match = matcher.Match(
                rawName: studentName,
                scope: NameNormalizer.ContainsCyrillic(studentName)
                    ? NameMatchScope.PackageCyrillic
                    : NameMatchScope.PackageLatin);
            if (!match.HasValue)
            {
                reasons.Add($"'{studentName}': {match.Reason}");
                continue;
            }

            scoreByStudent.TryGetValue(match.StudentId, out var previousScore);
            scoreByStudent[match.StudentId] = previousScore + match.Score;
        }

        if (scoreByStudent.Count == 0)
        {
            var reason = reasons.Count == 0
                ? "no OCR student name was found"
                : string.Join("; ", reasons);
            return StudentMatchResult.NoMatch(reason);
        }

        var orderedScores = scoreByStudent
            .OrderByDescending(x => x.Value)
            .ToArray();
        var best = orderedScores[0];
        var secondScore = orderedScores.Length > 1 ? orderedScores[1].Value : 0;
        if (best.Value < StudentNameMatcher.MinimumClearScore)
        {
            return StudentMatchResult.NoMatch($"low confidence score={best.Value:0.##}");
        }

        if (secondScore > 0 && best.Value - secondScore < StudentNameMatcher.MinimumScoreGap)
        {
            return StudentMatchResult.NoMatch(
                $"ambiguous group match best={best.Value:0.##}, second={secondScore:0.##}");
        }

        return StudentMatchResult.Match(
            studentId: best.Key,
            score: best.Value);
    }

    private static bool TryMapBucket(
        ExtractedThesisDocumentInfo info,
        out ScannedThesisDocumentType bucket)
    {
        switch (info.Type)
        {
            case ThesisDocumentType.TitlePage:
            {
                bucket = info.DocumentLanguage == DocumentLanguage.Ru
                    ? ScannedThesisDocumentType.TitlePageRu
                    : ScannedThesisDocumentType.TitlePageRo;
                return true;
            }
            case ThesisDocumentType.Declaration:
            {
                bucket = ScannedThesisDocumentType.Declaration;
                return true;
            }
            case ThesisDocumentType.Aviz:
            {
                bucket = ScannedThesisDocumentType.Aviz;
                return true;
            }
            case ThesisDocumentType.Formular:
            {
                bucket = ScannedThesisDocumentType.Formular;
                return true;
            }
            default:
            {
                bucket = default;
                return false;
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

// For now just these fields
sealed class ThesisData
{
    public required Name StudentName;
    public string? RussianThesisName;
    public required string RomanianThesisName;
}

public readonly record struct ClassifiedPageInfo(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

readonly record struct PageStudentMatch(
    ClassifiedPageInfo Page,
    StudentMatchResult Match);

sealed class PackUpZipsSummary
{
    public int ScannedPdfsProcessed;
    public int GeneratedImages;
    public readonly HashSet<LocalStudentId> MatchedStudentIndices = [];
    public int PackagesCreated;
    public int SkippedPackages;
    public int UnmatchedOrAmbiguousDocuments;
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

    [Option("ScanPaths")]
    public required List<string> ScannedPdfPaths { get; set; }

    [Option("ScanPaths")]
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

public sealed class NothingNameRemapper : INameRemapper
{
    public ScheduleLib.Parsing.Name RemapName(ScheduleLib.Parsing.Name name)
    {
        return name;
    }
}
