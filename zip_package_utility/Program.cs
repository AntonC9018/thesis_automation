using System.Text.Encodings.Web;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using System.Text;
using System.Text.RegularExpressions;
using CommandDotNet;
using DocumentDatabase;
using FmiWebsiteInterop.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using ScheduleLib;
using ScheduleLib.Core.Services;
using ScheduleLib.Helper;
using ScheduleLib.Theses.Parsing;
using SimpleName;
using SkiaSharp;
using ThesisReview.Common;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;
using System.IO.Pipelines;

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

        var thesisPdfs = importService.ImportPdfPaths(
            inputPaths: packArgs.ThesisPdfPaths,
            basePathTag: BasePathTag.ThesisPdf);
        foreach (var thesisPdf in thesisPdfs)
        {
            Console.WriteLine($"Imported thesis PDF: {db.Get(thesisPdf).FullPath}");
        }
        var workbookMatcher = StudentNameMatcher.CreateWorkbookMatcher(students);
        ParseAndMatchThesisPdfs(new(thesisPdfs), students, workbookMatcher, db, summary);

        var scannedPdfIds = importService.ImportPdfPaths(
            inputPaths: packArgs.ScannedPdfPaths,
            basePathTag: BasePathTag.ScannedPdf);
        summary.ScannedPdfsProcessed = scannedPdfIds.Count;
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
        var ids = importService.ImportPngDirectory(Path.GetFullPath(args.ScannedImagesPath));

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
        AscendingDocumentIds thesisPdfIds,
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
        StudentPackageState student,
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
        StudentPackageState student,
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
        out StudentPackageDocumentBucket bucket)
    {
        switch (info.Type)
        {
            case ThesisDocumentType.TitlePage:
                bucket = info.DocumentLanguage == DocumentLanguage.Ru
                    ? StudentPackageDocumentBucket.TitlePageRu
                    : StudentPackageDocumentBucket.TitlePageRo;
                return true;
            case ThesisDocumentType.Declaration:
                bucket = StudentPackageDocumentBucket.Declaration;
                return true;
            case ThesisDocumentType.Aviz:
                bucket = StudentPackageDocumentBucket.Aviz;
                return true;
            case ThesisDocumentType.Formular:
                bucket = StudentPackageDocumentBucket.Formular;
                return true;
            default:
                bucket = default;
                return false;
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Temp directory cleanup skipped: {directory}: {ex.Message}");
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

        var scannedPdfIds = importService.ImportPdfPaths(
            inputPaths: args.ScansPaths,
            basePathTag: BasePathTag.ScannedPdf);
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

readonly record struct FileImportCandidate(
    BasePath BasePath,
    string FilePath);

public readonly record struct ClassifiedPageInfo(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

readonly record struct PageStudentMatch(
    ClassifiedPageInfo Page,
    StudentMatchResult Match);

public enum StudentPackageDocumentBucket
{
    TitlePageRo,
    TitlePageRu,
    Declaration,
    Aviz,
    Formular,
}

sealed class PackUpZipsSummary
{
    public int ScannedPdfsProcessed;
    public int GeneratedImages;
    public readonly HashSet<LocalStudentId> MatchedStudentIndices = [];
    public int PackagesCreated;
    public int SkippedPackages;
    public int UnmatchedOrAmbiguousDocuments;
}

public sealed class StudentPackageState
{
    public StudentPackageState(Thesis thesis)
    {
        Thesis = thesis;
        LatinAliases.Add(StudentDisplayName);
    }

    public Thesis Thesis { get; }
    public OptionalDocumentId OriginalThesisPdfId { get; set; } = OptionalDocumentId.Null;
    public List<ThesisTitlePageData> OriginalTitlePages { get; } = [];
    public List<string> LatinAliases { get; } = [];
    public List<string> CyrillicAliases { get; } = [];
    public OneForEachEnumMemberArray<StudentPackageDocumentBucket, List<ClassifiedPageInfo>> Buckets { get; } =
        CreateBuckets();

    public string StudentDisplayName => Thesis.StudentName.ToString();
    public string TeacherDisplayName => Thesis.TeacherName.ToString();

    public bool HasRussianOriginalTitlePage =>
        OriginalTitlePages.Any(x =>
            x.Language == ThesisReview.WrittenThesisLanguage.Ru
            && (!string.IsNullOrWhiteSpace(x.Author)
                || !string.IsNullOrWhiteSpace(x.Title)))
        || CyrillicAliases.Count > 0;

    public void AddAliasesFromTitlePages(IEnumerable<ThesisTitlePageData> titlePages)
    {
        foreach (var page in titlePages)
        {
            if (string.IsNullOrWhiteSpace(page.Author))
            {
                continue;
            }

            var target = NameNormalizer.ContainsCyrillic(page.Author)
                ? CyrillicAliases
                : LatinAliases;
            if (!target.Any(x => IgnoreDiacriticsAndCaseComparer.Instance.Equals(x, page.Author)))
            {
                target.Add(page.Author);
            }
        }
    }

    public IReadOnlyList<ClassifiedPageInfo> GetPages(StudentPackageDocumentBucket bucket)
    {
        return Buckets[bucket]
            .OrderBy(x => x.ImageId.Value)
            .ToArray();
    }

    public IEnumerable<DocumentId> GetAllPackageImageIds()
    {
        foreach (var bucket in Buckets)
        {
            foreach (var page in bucket.Value)
            {
                yield return page.ImageId;
            }
        }
    }

    private static OneForEachEnumMemberArray<StudentPackageDocumentBucket, List<ClassifiedPageInfo>> CreateBuckets()
    {
        var buckets = OneForEach.Enum<StudentPackageDocumentBucket>().CreateArray<List<ClassifiedPageInfo>>();
        foreach (var b in buckets)
        {
            b.Value = [];
        }
        return buckets;
    }
}

enum NameScript
{
    Latin,
    Cyrillic,
}

enum NameMatchScope
{
    WorkbookLatin,
    PackageLatin,
    PackageCyrillic,
}

readonly record struct NormalizedName(
    NameScript Script,
    string Ordered,
    string[] Tokens)
{
    public bool IsValid => Tokens.Length >= 2;
}

readonly record struct StudentMatchResult(
    LocalStudentId StudentId,
    double Score,
    string Reason)
{
    public bool HasValue => StudentId.Value >= 0;

    public static StudentMatchResult Match(
        LocalStudentId studentId,
        double score)
    {
        return new(
            StudentId: studentId,
            Score: score,
            Reason: "");
    }

    public static StudentMatchResult NoMatch(string reason)
    {
        return new(
            StudentId: new(-1),
            Score: 0,
            Reason: reason);
    }
}

readonly record struct StudentNameAlias(
    LocalStudentId StudentId,
    string DisplayName,
    NormalizedName Normalized,
    bool IsWorkbookName);

sealed class StudentNameMatcher
{
    public const double MinimumClearScore = 82;
    public const double MinimumScoreGap = 8;

    private readonly IReadOnlyList<StudentNameAlias> _aliases;

    private StudentNameMatcher(IReadOnlyList<StudentNameAlias> aliases)
    {
        _aliases = aliases;
    }

    public static StudentNameMatcher CreateWorkbookMatcher(StudentPackageCollection students)
    {
        var aliases = new List<StudentNameAlias>();
        foreach (var studentId in students.Ids)
        {
            var student = students[studentId];
            AddAlias(
                aliases: aliases,
                studentId: studentId,
                displayName: student.StudentDisplayName,
                isWorkbookName: true);
        }

        return new(aliases);
    }

    public static StudentNameMatcher CreatePackageMatcher(StudentPackageCollection students)
    {
        var aliases = new List<StudentNameAlias>();
        foreach (var studentId in students.Ids)
        {
            var student = students[studentId];
            AddAlias(
                aliases: aliases,
                studentId: studentId,
                displayName: student.StudentDisplayName,
                isWorkbookName: true);
            foreach (var alias in student.LatinAliases)
            {
                AddAlias(
                    aliases: aliases,
                    studentId: studentId,
                    displayName: alias,
                    isWorkbookName: false);
            }
            foreach (var alias in student.CyrillicAliases)
            {
                AddAlias(
                    aliases: aliases,
                    studentId: studentId,
                    displayName: alias,
                    isWorkbookName: false);
            }
        }

        return new(aliases);
    }

    public StudentMatchResult Match(
        string rawName,
        NameMatchScope scope)
    {
        var query = NameNormalizer.Normalize(rawName);
        if (!query.IsValid)
        {
            return StudentMatchResult.NoMatch($"invalid OCR name '{rawName}'");
        }

        var candidateScores = new Dictionary<LocalStudentId, (double Score, string Alias)>();
        var candidateCount = 0;
        foreach (var alias in _aliases)
        {
            if (!IsAliasInScope(alias, scope))
            {
                continue;
            }
            candidateCount++;

            var score = NameNormalizer.Score(query, alias.Normalized);
            if (score <= 0)
            {
                continue;
            }

            if (!candidateScores.TryGetValue(alias.StudentId, out var previous)
                || score > previous.Score)
            {
                candidateScores[alias.StudentId] = (score, alias.DisplayName);
            }
        }

        if (candidateCount == 0)
        {
            return StudentMatchResult.NoMatch($"no candidate names for scope {scope}");
        }

        if (candidateScores.Count == 0)
        {
            return StudentMatchResult.NoMatch($"no name match for '{rawName}'");
        }

        var ordered = candidateScores
            .OrderByDescending(x => x.Value.Score)
            .ToArray();
        var best = ordered[0];
        var secondScore = ordered.Length > 1 ? ordered[1].Value.Score : 0;
        if (best.Value.Score < MinimumClearScore)
        {
            return StudentMatchResult.NoMatch(
                $"low confidence for '{rawName}' score={best.Value.Score:0.##}");
        }

        if (secondScore > 0 && best.Value.Score - secondScore < MinimumScoreGap)
        {
            return StudentMatchResult.NoMatch(
                $"ambiguous name '{rawName}' best={best.Value.Score:0.##}, second={secondScore:0.##}");
        }

        return StudentMatchResult.Match(
            studentId: best.Key,
            score: best.Value.Score);
    }

    private static bool IsAliasInScope(
        StudentNameAlias alias,
        NameMatchScope scope)
    {
        return scope switch
        {
            NameMatchScope.WorkbookLatin =>
                alias.IsWorkbookName && alias.Normalized.Script == NameScript.Latin,
            NameMatchScope.PackageLatin =>
                alias.Normalized.Script == NameScript.Latin,
            NameMatchScope.PackageCyrillic =>
                alias.Normalized.Script == NameScript.Cyrillic,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
        };
    }

    private static void AddAlias(
        List<StudentNameAlias> aliases,
        LocalStudentId studentId,
        string displayName,
        bool isWorkbookName)
    {
        var normalized = NameNormalizer.Normalize(displayName);
        if (!normalized.IsValid)
        {
            return;
        }

        if (aliases.Any(x =>
                x.StudentId == studentId
                && x.Normalized.Ordered == normalized.Ordered))
        {
            return;
        }

        aliases.Add(new(
            StudentId: studentId,
            DisplayName: displayName,
            Normalized: normalized,
            IsWorkbookName: isWorkbookName));
    }
}

static class NameNormalizer
{
    public static bool ContainsCyrillic(string value)
    {
        return value.Any(c => c is >= '\u0400' and <= '\u052F');
    }

    public static NormalizedName Normalize(string value)
    {
        var script = ContainsCyrillic(value)
            ? NameScript.Cyrillic
            : NameScript.Latin;
        var input = script == NameScript.Latin
            ? DiacriticsHelper.RemoveDiacritics(value)
            : value;

        var builder = new StringBuilder(input.Length);
        var lastWasSeparator = true;
        foreach (var c in input.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetter(c))
            {
                builder.Append(char.ToUpperInvariant(c));
                lastWasSeparator = false;
                continue;
            }

            if (!lastWasSeparator)
            {
                builder.Append(' ');
                lastWasSeparator = true;
            }
        }

        var ordered = Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        var tokens = ordered.Length == 0
            ? []
            : ordered
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        return new(
            Script: script,
            Ordered: string.Join(' ', tokens),
            Tokens: tokens);
    }

    public static double Score(
        NormalizedName query,
        NormalizedName candidate)
    {
        if (query.Script != candidate.Script
            || !query.IsValid
            || !candidate.IsValid)
        {
            return 0;
        }

        if (query.Ordered == candidate.Ordered)
        {
            return 100;
        }

        if (TokenSetsEqual(query.Tokens, candidate.Tokens))
        {
            return 96;
        }

        if (IsTokenSubset(query.Tokens, candidate.Tokens, minimumTokenScore: 1))
        {
            return 90;
        }

        if (IsTokenSubset(candidate.Tokens, query.Tokens, minimumTokenScore: 1))
        {
            return 90;
        }

        if (IsTokenSubset(query.Tokens, candidate.Tokens, minimumTokenScore: 0.84))
        {
            return 86;
        }

        if (IsTokenSubset(candidate.Tokens, query.Tokens, minimumTokenScore: 0.84))
        {
            return 86;
        }

        var coverage = Math.Min(
            TokenCoverage(sourceTokens: query.Tokens, targetTokens: candidate.Tokens),
            TokenCoverage(sourceTokens: candidate.Tokens, targetTokens: query.Tokens));
        return coverage >= 0.84 ? coverage * 94 : 0;
    }

    private static bool TokenSetsEqual(
        string[] a,
        string[] b)
    {
        return a.Length == b.Length
               && a.ToHashSet(StringComparer.Ordinal).SetEquals(b);
    }

    private static bool IsTokenSubset(
        string[] subset,
        string[] fullSet,
        double minimumTokenScore)
    {
        var used = new bool[fullSet.Length];
        foreach (var token in subset)
        {
            var bestIndex = -1;
            var bestScore = 0d;
            for (var i = 0; i < fullSet.Length; i++)
            {
                if (used[i])
                {
                    continue;
                }

                var score = TokenSimilarity(token, fullSet[i]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0 || bestScore < minimumTokenScore)
            {
                return false;
            }

            used[bestIndex] = true;
        }

        return true;
    }

    private static double TokenCoverage(
        string[] sourceTokens,
        string[] targetTokens)
    {
        if (sourceTokens.Length == 0)
        {
            return 0;
        }

        var used = new bool[targetTokens.Length];
        var scoreSum = 0d;
        foreach (var token in sourceTokens)
        {
            var bestIndex = -1;
            var bestScore = 0d;
            for (var i = 0; i < targetTokens.Length; i++)
            {
                if (used[i])
                {
                    continue;
                }

                var score = TokenSimilarity(token, targetTokens[i]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }

            if (bestIndex >= 0 && bestScore >= 0.7)
            {
                used[bestIndex] = true;
                scoreSum += bestScore;
            }
        }

        return scoreSum / sourceTokens.Length;
    }

    private static double TokenSimilarity(
        string a,
        string b)
    {
        if (a == b)
        {
            return 1;
        }

        var minLength = Math.Min(a.Length, b.Length);
        if (minLength < 5)
        {
            return 0;
        }

        var distance = LevenshteinDistance(a, b);
        if (distance == 1)
        {
            return 0.92;
        }

        if (minLength >= 7 && distance == 2)
        {
            return 0.84;
        }

        return 0;
    }

    private static int LevenshteinDistance(
        string a,
        string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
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
