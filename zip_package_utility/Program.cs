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
    private const float PdfImagePageScale = 4.27f;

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
        services.AddSingleton<UniquePathDocumentDb>();
        services.AddSingleton<DocumentDb>();
        services.AddSingleton<IDocumentDb>(sp => sp.GetRequiredService<UniquePathDocumentDb>());
        services.AddSingleton<RelatedDocuments>();
        services.AddSingleton<RelatedPaths>();
        services
            .AddOptions<ScannedThesisDocumentsRecognizerSettings>()
            .BindConfiguration("ScannedThesisImages");
        services.AddTransient<ScannedThesisDocumentsRecognizer>();
        services.AddSingleton<LimitedPool<ScannedThesisDocumentsRecognizer>>();
        services.AddSingleton<PooledObjectPolicy<ScannedThesisDocumentsRecognizer>, RecognizerPoolPolicy>();
        services.AddOptions<LimitedPoolSettings<ScannedThesisDocumentsRecognizer>>().Configure(opts =>
        {
            opts.Count = 8;
        });
        services.AddScoped<ScannedThesisDocumentClassifier>();
        services.AddSingleton<RelatedPaths>();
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


        // TODO: 
        // This should be in an abstraction. 
        // Put this in another file. 
        // Use LocalStudentId instead of int as index.
        // This should be done AFTER the inputs paths are handled.
        var students = thesesList.Items
            .Select(thesis => new StudentPackageState(thesis))
            .ToList();
        Console.WriteLine($"Parsed thesis workbook: {students.Count} students from {packArgs.ThesisExcelPath}");

        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
        var relatedDocuments = scope.ServiceProvider.GetRequiredService<RelatedDocuments>();

        var thesisPdfs = ImportThesisPdfDirectories(packArgs.ThesisPdfPaths, db).ToList();
        var workbookMatcher = StudentNameMatcher.CreateWorkbookMatcher(students);
        ParseAndMatchThesisPdfs(thesisPdfs, students, workbookMatcher, db, summary);

        var scannedPdfIds = ImportScannedPdfDirectories(packArgs.ScannedPdfPaths, db, summary).ToList();
        var splitImages = await SplitScannedPdfsToImages(
            scannedPdfIds,
            outputDir: packArgs.ScannedPngsPath,
            // TODO: Too many params, make a scoped abstraction that injects these. Move all logic that has to do with this to another file.
            db,
            relatedDocuments,
            summary,
            cancellationToken);
        var imageInfoById = splitImages.ToDictionary(x => x.ImageId);

        var classifier = scope.ServiceProvider.GetRequiredService<ScannedThesisDocumentClassifier>();
        var classified = (await classifier.Classify(
                splitImages.Select(x => x.ImageId),
                cancellationToken))
            // Explain why tf you need this??
            .Select(x => new ClassifiedPageInfo(
                ImageId: x.Id,
                SplitInfo: imageInfoById[x.Id],
                Classification: x.Classification))
            .OrderBy(x => x.SplitInfo.SourcePdfOrder)
            .ThenBy(x => x.SplitInfo.PageNumber)
            .ToList();

        foreach (var page in classified)
        {
            var sourceDoc = db.Get(page.SplitInfo.SourcePdfId);
            // If this is just going to be printed, why tf does it need to flow through
            // the entire program without any sort of abstraction?
            // Assume every component is separate and communicates the paths and 
            // the files primarily via the document databse.
            Console.WriteLine(
                "OCR classification result: " +
                $"{sourceDoc.FilePath} page {page.SplitInfo.PageNumber}: " +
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
            db,
            summary);

        Directory.CreateDirectory(Path.GetFullPath(packArgs.OutputDir));
        await CreateStudentPackages(
            students,
            // This should be registered in the db
            // Link the items as well to the original documents via RelatedDocuments
            // Make a helper because the BasePath creation code is going to get duplicated a lot.
            Path.GetFullPath(packArgs.OutputDir),
            db,
            summary,
            cancellationToken);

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

        // Move to ImportScannedPngDirectory
        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
        var ids = ImportScannedPngDirectory(Path.GetFullPath(args.ScannedImagesPath), db);

        var classifier = scope.ServiceProvider.GetRequiredService<ScannedThesisDocumentClassifier>();

        var results = await classifier.Classify(ids, cancellationToken);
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

    private static IEnumerable<DocumentId> ImportScannedPngDirectory(
        string path,
        IDocumentDb db)
    {
        var basePath = new BasePath(path);
        var images = Directory.EnumerateFiles(basePath, searchPattern: "*.png");
        var basePathId = db.EnsureBasePath(new()
        {
            BasePath = basePath,
            Tag = BasePathTag.ScannedPng,
        }).Id;
        var ids = images.Select(x => db.EnsureDocument(new()
        {
            BasePath = basePathId,
            DocumentFormat = DocumentFormat1.Png,
            FilePath = FilePath.CreateRelativeToBasePath(basePath: basePath, x),
        }).Id);
        return ids;
    }

    private static IEnumerable<DocumentId> ImportThesisPdfDirectories(
        IReadOnlyList<string> thesisPdfPaths,
        IDocumentDb db)
    {
        foreach (var group in EnumeratePdfImportCandidates(thesisPdfPaths)
                     .GroupBy(x => x.BasePath))
        {
            var basePath = group.Key;
            var basePathId = db.EnsureBasePath(new()
            {
                BasePath = basePath,
                Tag = BasePathTag.ThesisPdf,
            }).Id;

            foreach (var file in group.OrderBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                var doc = db.EnsureDocument(new()
                {
                    DocumentFormat = DocumentFormat1.Pdf,
                    FilePath = FilePath.CreateRelativeToBasePath(basePath: basePath, file.FilePath),
                    BasePath = basePathId,
                });
                Console.WriteLine($"Imported thesis PDF: {doc.FullPath}");
                yield return doc.Id;
            }
        }
    }

    private static IEnumerable<DocumentId> ImportScannedPdfDirectories(
        IReadOnlyList<string> scanPaths,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var group in EnumeratePdfImportCandidates(scanPaths)
                     .GroupBy(x => x.BasePath))
        {
            var basePath = group.Key;
            var basePathId = db.EnsureBasePath(new()
            {
                BasePath = basePath,
                Tag = BasePathTag.ScannedPdf,
            }).Id;

            foreach (var file in group.OrderBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                var doc = db.EnsureDocument(new()
                {
                    DocumentFormat = DocumentFormat1.Pdf,
                    FilePath = FilePath.CreateRelativeToBasePath(basePath: basePath, file.FilePath),
                    BasePath = basePathId,
                });
                // This is a reusable function, why the fuck would this be here.
                summary.ScannedPdfsProcessed++;
                Console.WriteLine($"Imported scanned PDF: {doc.FullPath}");
                yield return doc.Id;
            }
        }
    }

    private static IEnumerable<FileImportCandidate> EnumeratePdfImportCandidates(
        IEnumerable<string> inputPaths)
    {
        var enumOptions = new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = true,
        };

        foreach (var inputPath in inputPaths)
        {
            var fullPath = Path.GetFullPath(inputPath);
            if (File.Exists(fullPath))
            {
                var directory = Path.GetDirectoryName(fullPath)
                    ?? throw new InvalidOperationException($"No directory for file path '{fullPath}'.");
                yield return new(
                    BasePath: new(Path.GetFullPath(directory)),
                    FilePath: fullPath);
                continue;
            }

            if (!Directory.Exists(fullPath))
            {
                Console.WriteLine($"PDF input path skipped because it does not exist: {fullPath}");
                continue;
            }

            var basePath = new BasePath(fullPath);
            foreach (var file in Directory
                         .EnumerateFiles(fullPath, searchPattern: "*.pdf", enumOptions)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                yield return new(
                    BasePath: basePath,
                    FilePath: file);
            }
        }
    }

    private static void ParseAndMatchThesisPdfs(
        IReadOnlyList<DocumentId> thesisPdfIds,
        IReadOnlyList<StudentPackageState> students,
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

            var student = students[match.StudentIndex];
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

    private static async Task<IReadOnlyList<SplitImageInfo>> SplitScannedPdfsToImages(
        IReadOnlyList<DocumentId> scannedPdfIds,
        string outputDir,
        IDocumentDb db,
        RelatedDocuments relatedDocuments,
        // THIS ARGUMENT SHOULD NOT BE HERE
        PackUpZipsSummary summary,
        CancellationToken cancellationToken)
    {
        // This should COME IN already created.
        Directory.CreateDirectory(outputDir);
        var outputBasePath = new BasePath(Path.GetFullPath(outputDir));
        var outputBasePathId = db.EnsureBasePath(new()
        {
            BasePath = outputBasePath,
            Tag = BasePathTag.ScannedPng,
        }).Id;
        var splitImages = new List<SplitImageInfo>();
        var imageLock = new object();

        await Parallel.ForAsync(0, scannedPdfIds.Count, cancellationToken, async (sourceOrder, cancellationToken) =>
        {
            var sourcePdfId = scannedPdfIds[sourceOrder];
            var sourceDoc = db.Get(sourcePdfId);
            RegisterOutput registerOutput = pageNumber =>
            {
                var imageFileName = $"{sourceOrder:D4}-page-{pageNumber:D4}.png";
                DocumentAccessor imageDoc;
                lock (imageLock)
                {
                    imageDoc = db.EnsureDocument(new()
                    {
                        BasePath = outputBasePathId,
                        DocumentFormat = DocumentFormat1.Png,
                        FilePath = new(imageFileName),
                    });
                    relatedDocuments.Add(sourcePdfId, imageDoc.Id);
                    splitImages.Add(new(
                        ImageId: imageDoc.Id,
                        SourcePdfId: sourcePdfId,
                        SourcePdfOrder: sourceOrder,
                        PageNumber: pageNumber));

                    // Should not be here 
                    summary.GeneratedImages++;
                }

                Console.WriteLine(
                    $"Generated PNG page: {sourceDoc.FilePath} page {pageNumber} -> {imageDoc.FilePath}");
                return imageDoc.FullPath;
            };

            await using var inputStream = sourceDoc.OpenReadStream();
            await PdfImageSplitter.SplitToImages(
                pdfStream: inputStream,
                registerOutput: registerOutput,
                cancellationToken: cancellationToken,
                scale: PdfImagePageScale);
        });

        return splitImages
            .OrderBy(x => x.SourcePdfOrder)
            .ThenBy(x => x.PageNumber)
            .ToArray();
    }

    private static void AssignClassifiedPagesToStudents(
        IReadOnlyList<ClassifiedPageInfo> classifiedPages,
        IReadOnlyList<StudentPackageState> students,
        StudentNameMatcher packageMatcher,
        RelatedDocuments relatedDocuments,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        foreach (var group in classifiedPages.GroupBy(x => relatedDocuments.GroupKey(x.ImageId)))
        {
            var pages = group
                .OrderBy(x => x.SplitInfo.SourcePdfOrder)
                .ThenBy(x => x.SplitInfo.PageNumber)
                .ToArray();
            var sourceDoc = db.Get(pages[0].SplitInfo.SourcePdfId);
            var pageMatches = pages
                .Select(x => new PageStudentMatch(
                    Page: x,
                    Match: MatchClassifiedPage(x, packageMatcher)))
                .ToArray();
            var matchedStudentIndices = pageMatches
                .Where(x => x.Match.HasValue)
                .Select(x => x.Match.StudentIndex)
                .Distinct()
                .ToArray();

            if (matchedStudentIndices.Length == 0)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                var reasons = pageMatches
                    .Where(x => !x.Match.HasValue && !string.IsNullOrWhiteSpace(x.Page.Classification.StudentName))
                    .Select(x => $"'{x.Page.Classification.StudentName}': {x.Match.Reason}")
                    .ToArray();
                Console.WriteLine(
                    $"Student match result: scanned PDF {sourceDoc.FilePath}: skipped; " +
                    (reasons.Length == 0 ? "no OCR student name was found" : string.Join("; ", reasons)));
                continue;
            }

            if (matchedStudentIndices.Length == 1)
            {
                var groupMatch = MatchClassifiedGroup(pages, packageMatcher);
                if (!groupMatch.HasValue)
                {
                    summary.UnmatchedOrAmbiguousDocuments++;
                    Console.WriteLine(
                        $"Student match result: scanned PDF {sourceDoc.FilePath}: skipped; {groupMatch.Reason}");
                    continue;
                }

                var student = students[groupMatch.StudentIndex];
                summary.MatchedStudentIndices.Add(student.Index);
                Console.WriteLine(
                    $"Student match result: scanned PDF {sourceDoc.FilePath}: " +
                    $"matched -> '{student.StudentDisplayName}' score={groupMatch.Score:0.##}");
                AssignPagesInSingleStudentGroup(
                    pages: pages,
                    student: student,
                    db: db);
                continue;
            }

            Console.WriteLine(
                $"Student match result: scanned PDF {sourceDoc.FilePath}: " +
                $"split into {matchedStudentIndices.Length} student page groups.");
            AssignPagesInMultiStudentGroup(
                pageMatches: pageMatches,
                students: students,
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
        IDocumentDb db)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            AssignPageToStudent(
                page: pages[i],
                student: student,
                db: db,
                bucketOverride: InferBucketFromNeighbors(pages, i));
        }
    }

    private static void AssignPagesInMultiStudentGroup(
        IReadOnlyList<PageStudentMatch> pageMatches,
        IReadOnlyList<StudentPackageState> students,
        IDocumentDb db,
        PackUpZipsSummary summary)
    {
        var currentStudentIndex = -1;
        var previousWasTitlePage = false;
        for (var i = 0; i < pageMatches.Count; i++)
        {
            var pageMatch = pageMatches[i];
            var page = pageMatch.Page;
            var nextMatchedStudentIndex = FindNextMatchedStudentIndex(pageMatches, i);
            var bucketOverride = InferBucketFromNeighbors(
                pages: pageMatches.Select(x => x.Page).ToArray(),
                index: i);

            var studentIndex = pageMatch.Match.HasValue
                ? pageMatch.Match.StudentIndex
                : -1;

            if (page.Classification.Type == ThesisDocumentType.Declaration
                && currentStudentIndex >= 0
                && previousWasTitlePage)
            {
                studentIndex = currentStudentIndex;
            }
            else if (studentIndex < 0
                     && bucketOverride == StudentPackageDocumentBucket.TitlePageRo
                     && nextMatchedStudentIndex >= 0)
            {
                studentIndex = nextMatchedStudentIndex;
            }

            if (studentIndex < 0)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: image {db.Get(page.ImageId).FilePath}: skipped; {pageMatch.Match.Reason}");
                previousWasTitlePage = page.Classification.Type == ThesisDocumentType.TitlePage;
                continue;
            }

            var student = students[studentIndex];
            summary.MatchedStudentIndices.Add(student.Index);
            AssignPageToStudent(
                page: page,
                student: student,
                db: db,
                bucketOverride: bucketOverride);

            currentStudentIndex = studentIndex;
            previousWasTitlePage = page.Classification.Type == ThesisDocumentType.TitlePage
                                   || bucketOverride is StudentPackageDocumentBucket.TitlePageRo
                                       or StudentPackageDocumentBucket.TitlePageRu;
        }
    }

    private static int FindNextMatchedStudentIndex(
        IReadOnlyList<PageStudentMatch> pageMatches,
        int index)
    {
        for (var i = index + 1; i < pageMatches.Count; i++)
        {
            if (pageMatches[i].Match.HasValue)
            {
                return pageMatches[i].Match.StudentIndex;
            }
        }

        return -1;
    }

    private static StudentPackageDocumentBucket? InferBucketFromNeighbors(
        IReadOnlyList<ClassifiedPageInfo> pages,
        int index)
    {
        var page = pages[index];
        if (page.Classification.Type != ThesisDocumentType.None)
        {
            return null;
        }

        if (index + 1 < pages.Count
            && pages[index + 1].Classification.Type == ThesisDocumentType.TitlePage
            && pages[index + 1].Classification.DocumentLanguage == DocumentLanguage.Ru)
        {
            return StudentPackageDocumentBucket.TitlePageRo;
        }

        return null;
    }

    private static void AssignPageToStudent(
        ClassifiedPageInfo page,
        StudentPackageState student,
        IDocumentDb db,
        StudentPackageDocumentBucket? bucketOverride)
    {
        StudentPackageDocumentBucket bucket;
        if (bucketOverride is { } value)
        {
            bucket = value;
        }
        else if (!TryMapBucket(page.Classification, out bucket))
        {
            Console.WriteLine(
                $"Student match result: image {db.Get(page.ImageId).FilePath}: " +
                $"student '{student.StudentDisplayName}' assigned, no package bucket for type={page.Classification.Type}.");
            return;
        }

        student.Buckets[bucket].Add(page);
    }

    private static StudentMatchResult MatchClassifiedGroup(
        IReadOnlyList<ClassifiedPageInfo> pages,
        StudentNameMatcher matcher)
    {
        var scoreByStudent = new Dictionary<int, double>();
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

            scoreByStudent.TryGetValue(match.StudentIndex, out var previousScore);
            scoreByStudent[match.StudentIndex] = previousScore + match.Score;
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
            studentIndex: best.Key,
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

    private static async Task CreateStudentPackages(
        IReadOnlyList<StudentPackageState> students,
        string outputDir,
        IDocumentDb db,
        PackUpZipsSummary summary,
        CancellationToken cancellationToken)
    {
        foreach (var student in students)
        {
            var skipReason = GetPackageSkipReason(student);
            if (skipReason is not null)
            {
                summary.SkippedPackages++;
                Console.WriteLine(
                    $"Package skipped: '{student.StudentDisplayName}': {skipReason}");
                continue;
            }

            var pipe = new Pipe();

            var writerTask = Task.Run(async () =>
            {
                await using var zipStream = pipe.Writer.AsStream(leaveOpen: false);
                await using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true);

                Task<Stream> Entry(string name)
                {
                    var entry = archive.CreateEntry(name);
                    return entry.OpenAsync(cancellationToken);
                }

                {
                    await using var e = await Entry("aviz.pdf");
                    await WriteImagesPdf(
                        pages: student.GetSortedPages(StudentPackageDocumentBucket.Aviz),
                        output: e,
                        db: db,
                        cancellationToken);
                }
                {
                    await using var e = await Entry("formular.pdf");
                    await WriteImagesPdf(
                        pages: student.GetSortedPages(StudentPackageDocumentBucket.Formular),
                        output: e,
                        db: db,
                        cancellationToken);
                }
                {
                    await using var e = await Entry("teza.pdf");
                    await PatchThesisPdf(
                        student: student,
                        output: e,
                        db: db,
                        cancellationToken);
                }
            });

            {
                var teacherDir = Path.Combine(outputDir, SanitizePathSegment(student.TeacherDisplayName));
                Directory.CreateDirectory(teacherDir);
                var zipPath = Path.Combine(teacherDir, $"{SanitizePathSegment(student.StudentDisplayName)}.zip");
                if (File.Exists(zipPath))
                {
                    File.Delete(zipPath);
                }
                await using var readerStream = pipe.Reader.AsStream();

                var outputStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write);
                await readerStream.CopyToAsync(outputStream, cancellationToken);

                summary.PackagesCreated++;
                Console.WriteLine($"Package created: {zipPath}");
            }

        }
    }

    private static string? GetPackageSkipReason(StudentPackageState student)
    {
        if (!student.OriginalThesisPdfId.HasValue)
        {
            return "no matched original thesis PDF";
        }

        var missing = new List<string>();
        if (student.Buckets[StudentPackageDocumentBucket.TitlePageRo].Count == 0)
        {
            missing.Add("Romanian title page");
        }
        if (student.Buckets[StudentPackageDocumentBucket.Declaration].Count == 0)
        {
            missing.Add("declaration");
        }
        if (student.Buckets[StudentPackageDocumentBucket.Aviz].Count == 0)
        {
            missing.Add("aviz");
        }
        if (student.Buckets[StudentPackageDocumentBucket.Formular].Count == 0)
        {
            missing.Add("formular");
        }

        return missing.Count == 0
            ? null
            : $"missing {string.Join(", ", missing)}";
    }

    private static void PatchThesisPdf(
        StudentPackageState student,
        string outputPath,
        IDocumentDb db)
    {
        var originalThesisPdf = db.Get(student.OriginalThesisPdfId.Id);
        using var originalDocument = PdfDocument.Open(originalThesisPdf.FullPath);
        using var builder = new PdfDocumentBuilder();

        AddPngPage(
            builder: builder,
            imagePath: db.Get(student.GetSortedPages(StudentPackageDocumentBucket.TitlePageRo)[0].ImageId).FullPath);

        var russianTitlePages = student.GetSortedPages(StudentPackageDocumentBucket.TitlePageRu);
        if (russianTitlePages.Count > 0)
        {
            AddPngPage(
                builder: builder,
                imagePath: db.Get(russianTitlePages[0].ImageId).FullPath);
        }

        var skipTitlePages = student.HasRussianOriginalTitlePage ? 2 : 1;
        var effectiveLastPage = FindEffectiveLastPage(
            document: originalDocument,
            minimumPageNumber: skipTitlePages + 1);
        var replaceOriginalDeclaration =
            effectiveLastPage >= skipTitlePages + 1
            && LooksLikeDeclarationPage(originalDocument.GetPage(effectiveLastPage).Text);
        var lastPageToCopy = replaceOriginalDeclaration
            ? effectiveLastPage - 1
            : effectiveLastPage;

        for (var pageNumber = skipTitlePages + 1; pageNumber <= lastPageToCopy; pageNumber++)
        {
            builder.AddPage(
                document: originalDocument,
                pageNumber: pageNumber);
        }

        var declarationPages = student.GetSortedPages(StudentPackageDocumentBucket.Declaration);
        AddPngPage(
            builder: builder,
            imagePath: db.Get(declarationPages[0].ImageId).FullPath);

        File.WriteAllBytes(outputPath, builder.Build());
        Console.WriteLine(
            $"Patched thesis PDF: {student.StudentDisplayName}: " +
            $"skipTitlePages={skipTitlePages}, " +
            $"replacedDeclaration={replaceOriginalDeclaration}, " +
            $"output={outputPath}");
    }

    private static int FindEffectiveLastPage(
        PdfDocument document,
        int minimumPageNumber)
    {
        var pageNumber = document.NumberOfPages;
        while (pageNumber >= minimumPageNumber
               && IsBlankPdfPage(document.GetPage(pageNumber).Text))
        {
            pageNumber--;
        }

        return pageNumber;
    }

    private static bool IsBlankPdfPage(string text)
    {
        return string.IsNullOrWhiteSpace(text);
    }

    // TODO: Use the parser utility
    private static bool LooksLikeDeclarationPage(string text)
    {
        var normalized = NormalizeDocumentTextForSearch(text);
        return normalized.Contains("DECLARATIE PRIVIND CONTRIBUTIA", StringComparison.Ordinal)
               || normalized.Contains("UTILIZAREA INSTRUMENTELOR DE INTELIGEN", StringComparison.Ordinal)
               || normalized.Contains("SUBSEMNAT", StringComparison.Ordinal)
               && normalized.Contains("DECLAR", StringComparison.Ordinal);
    }

    private static string NormalizeDocumentTextForSearch(string value)
    {
        var withoutDiacritics = DiacriticsHelper.RemoveDiacritics(value);
        return Regex.Replace(withoutDiacritics.ToUpperInvariant(), @"\s+", " ").Trim();
    }

    private static async Task WriteImagesPdf(
        IReadOnlyList<ClassifiedPageInfo> pages,
        Stream output,
        IDocumentDb db,
        CancellationToken cancellationToken)
    {
        using var builder = new PdfDocumentBuilder();
        foreach (var page in pages)
        {
            var imageDoc = db.Get(page.ImageId);
            await using var image = imageDoc.OpenReadStream();
            AddPngPage(builder, image);
        }

        // No overload for immediate write, have to copy.
        var arr = builder.Build();
        await output.WriteAsync(arr, cancellationToken);
    }

    private static void AddPngPage(
        PdfDocumentBuilder builder,
        Stream stream)
    {
        PdfPageBuilder page;
        (float Width, float Height) dims;
        {
            using var skStream = new SKManagedStream(stream, disposeManagedStream: false);
            using var codec = SKCodec.Create(skStream);
            float width = codec.Info.Width / PdfImagePageScale;
            float height = codec.Info.Height / PdfImagePageScale;
            page = builder.AddPage(
                width: width,
                height: height);
            dims = (width, height);
            stream.Seek(0, SeekOrigin.Begin);
        }

        page.AddPng(
            stream,
            new PdfRectangle(
                x1: 0,
                y1: 0,
                x2: dims.Width,
                y2: dims.Height));
    }

    // TODO: This is way too confusing, not clear what it does at all, refactor.
    private static string SanitizePathSegment(string value)
    {
        // Why is this not cached in any way? There's SearchValues
        var invalidChars = Path.GetInvalidFileNameChars().ToHashSet();
        var builder = new StringBuilder(value.Length);
        var lastWasSpace = false;
        foreach (var c in value)
        {
            var next = invalidChars.Contains(c) || c is '/' or '\\' or ':' ? '_' : c;
            if (char.IsWhiteSpace(next))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                }
                lastWasSpace = true;
                continue;
            }

            builder.Append(next);
            lastWasSpace = false;
        }

        var sanitized = builder.ToString().Trim().Trim('.');
        return sanitized.Length == 0 ? "unknown" : sanitized;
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
        var enumOptions = new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = true,
        };

        var db = scope.ServiceProvider.GetRequiredService<UniquePathDocumentDb>();

        // Move to Import ScansDirectories
        var batch = new List<DocumentId>();
        foreach (var scanPath in args.ScansPaths)
        {
            var basePath = new BasePath(Path.GetFullPath(scanPath));
            var basePathId = db.EnsureBasePath(new(){
                BasePath = basePath,
                Tag = BasePathTag.ScannedPdf,
            }).Id;

            foreach (var filePath in Directory.EnumerateFiles(basePath, "*.pdf", enumOptions))
            {
                var added = db.TryAddDocument(new()
                {
                    DocumentFormat = DocumentFormat1.Pdf,
                    BasePath = basePathId,
                    FilePath = FilePath.CreateRelativeToBasePath(basePath, filePath),
                }, out var doc);
                _ = added;

                batch.Add(doc.Id);
            }
        }

        var relatedPaths = scope.ServiceProvider.GetRequiredService<RelatedPaths>();

        BasePathId outputDirId;
        {
            var outputDir = Path.GetFullPath(args.OutputDir);
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, recursive: true);
            }
            Directory.CreateDirectory(outputDir);

            outputDirId = db.EnsureBasePath(new()
            {
                BasePath = new(outputDir),
                Tag = BasePathTag.ScannedPng,
            }).Id;
        }

        var relatedDocuments = scope.ServiceProvider.GetRequiredService<RelatedDocuments>();

        await Parallel.ForAsync(0, batch.Count, cancellationToken, async (i, cancellationToken) =>
        {
            DocumentId docId = batch[i];

            var doc = db.Get(docId);
            var name = doc.FilePath;
            RegisterOutput getImageName = (int pageNumber) =>
            {
                var fileName = $"{i}-page-{pageNumber}.png";
                lock (db.Source)
                {
                    var image = db.GetOrAddDocument(new()
                    {
                        BasePath = outputDirId,
                        DocumentFormat = DocumentFormat1.Png,
                        FilePath = new(fileName),
                    });
                    relatedDocuments.Add(docId, image.Id);
                    return image.FullPath;
                }
            };

            await using var inputStream = doc.OpenReadStream();
            await PdfImageSplitter.SplitToImages(
                inputStream,
                getImageName,
                cancellationToken);
        });
    }
}

public static class FormatExtensions
{
    extension (DocumentFormat1)
    {
        public static DocumentFormat1 Png => new("png");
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

readonly record struct SplitImageInfo(
    DocumentId ImageId,
    // There's RelatedDocuments for this.
    DocumentId SourcePdfId,
    // What is the point of this? Why would we ever need this?
    int SourcePdfOrder,
    // Same, why??
    int PageNumber);

readonly record struct ClassifiedPageInfo(
    DocumentId ImageId,
    SplitImageInfo SplitInfo,
    ExtractedThesisDocumentInfo Classification);

readonly record struct PageStudentMatch(
    ClassifiedPageInfo Page,
    StudentMatchResult Match);

enum StudentPackageDocumentBucket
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
    public readonly HashSet<int> MatchedStudentIndices = [];
    public int PackagesCreated;
    public int SkippedPackages;
    public int UnmatchedOrAmbiguousDocuments;
}

public readonly record struct LocalStudentId(int Index);

sealed class StudentPackageState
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

    public IReadOnlyList<ClassifiedPageInfo> GetSortedPages(StudentPackageDocumentBucket bucket)
    {
        return Buckets[bucket]
            .OrderBy(x => x.SplitInfo.SourcePdfOrder)
            .ThenBy(x => x.SplitInfo.PageNumber)
            .ToArray();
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
    int StudentIndex,
    double Score,
    string Reason)
{
    public bool HasValue => StudentIndex >= 0;

    public static StudentMatchResult Match(
        int studentIndex,
        double score)
    {
        return new(
            StudentIndex: studentIndex,
            Score: score,
            Reason: "");
    }

    public static StudentMatchResult NoMatch(string reason)
    {
        return new(
            StudentIndex: -1,
            Score: 0,
            Reason: reason);
    }
}

readonly record struct StudentNameAlias(
    int StudentIndex,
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

    public static StudentNameMatcher CreateWorkbookMatcher(IReadOnlyList<StudentPackageState> students)
    {
        var aliases = new List<StudentNameAlias>();
        foreach (var student in students)
        {
            AddAlias(
                aliases: aliases,
                studentIndex: student.Index,
                displayName: student.StudentDisplayName,
                isWorkbookName: true);
        }

        return new(aliases);
    }

    public static StudentNameMatcher CreatePackageMatcher(IReadOnlyList<StudentPackageState> students)
    {
        var aliases = new List<StudentNameAlias>();
        foreach (var student in students)
        {
            AddAlias(
                aliases: aliases,
                studentIndex: student.Index,
                displayName: student.StudentDisplayName,
                isWorkbookName: true);
            foreach (var alias in student.LatinAliases)
            {
                AddAlias(
                    aliases: aliases,
                    studentIndex: student.Index,
                    displayName: alias,
                    isWorkbookName: false);
            }
            foreach (var alias in student.CyrillicAliases)
            {
                AddAlias(
                    aliases: aliases,
                    studentIndex: student.Index,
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

        var candidateScores = new Dictionary<int, (double Score, string Alias)>();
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

            if (!candidateScores.TryGetValue(alias.StudentIndex, out var previous)
                || score > previous.Score)
            {
                candidateScores[alias.StudentIndex] = (score, alias.DisplayName);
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
            studentIndex: best.Key,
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
        int studentIndex,
        string displayName,
        bool isWorkbookName)
    {
        var normalized = NameNormalizer.Normalize(displayName);
        if (!normalized.IsValid)
        {
            return;
        }

        if (aliases.Any(x =>
                x.StudentIndex == studentIndex
                && x.Normalized.Ordered == normalized.Ordered))
        {
            return;
        }

        aliases.Add(new(
            StudentIndex: studentIndex,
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

