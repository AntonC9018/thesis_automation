using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using CommandDotNet;
using DocumentDatabase;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using SimpleName;
using ThesisReview.Common;

sealed class Program
{
    public static int Main(string[] args)
    {
        return new AppRunner<Program>().Run(args);
    }

    public async Task ClassifyDocuments(
        ClassifyDocumentsArguments args,
        CancellationToken cancellationToken)
    {
        var images = Directory
            .EnumerateFiles(args.ScannedImagesPath, searchPattern: "*.png")
            .OrderBy(ParseScannedImageOrder)
            .ToArray();

        var services = new ServiceCollection();
        services.AddOptions<ScannedThesisDocumentsRecognizerSettings>().Configure(opts =>
        {
            opts.TesseractTrainedModelsDataPath = args.TesseractDataPath;
        });
        services.AddTransient<ScannedThesisDocumentsRecognizer>();
        var sp = services.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();

        var resultDict = new ConcurrentDictionary<string, ExtractedThesisDocumentInfo>();

        const int concurrencyLimit = 8;
        var pool = new LimitedPool<ScannedThesisDocumentsRecognizer>(
            new RecognizerPoolPolicy(sp),
            concurrencyLimit);

        await Parallel.ForEachAsync(images, cancellationToken, async (image, cancellationToken) => 
        {
            using var recognizer = await pool.Rent(cancellationToken);
            var output = await recognizer.Value.Recognize(image, cancellationToken);
            if (output is null)
            {
                Console.Error.WriteLine($"Could not determine the type of {image}");
                return;
            }
            resultDict.TryAdd(image, output);
        });

        var options = new JsonSerializerOptions()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        };
        var results = FillMissingDeclarationNames(resultDict);
        var serialized = JsonSerializer.Serialize(results, options: options);
        Console.WriteLine(serialized);
    }

    private static Dictionary<string, ExtractedThesisDocumentInfo> FillMissingDeclarationNames(
        ConcurrentDictionary<string, ExtractedThesisDocumentInfo> results)
    {
        var orderedResults = results
            .OrderBy(pair => ParseScannedImageOrder(pair.Key))
            .ToArray();

        ExtractedThesisDocumentInfo? latestTitlePage = null;
        var ret = new Dictionary<string, ExtractedThesisDocumentInfo>();

        foreach (var (filePath, info) in orderedResults)
        {
            var result = info;
            if (info.Type == ThesisDocumentType.TitlePage &&
                !string.IsNullOrWhiteSpace(info.StudentName))
            {
                latestTitlePage = info;
            }
            else if (info.Type == ThesisDocumentType.Declaration &&
                     latestTitlePage is not null)
            {
                result = new()
                {
                    Type = info.Type,
                    DocumentLanguage = info.DocumentLanguage,
                    StudentName = latestTitlePage.StudentName,
                    ThesisTitle = info.ThesisTitle ?? latestTitlePage.ThesisTitle,
                    Orientation = info.Orientation,
                };
            }

            ret.Add(filePath, result);
        }

        return ret;
    }

    private static ScannedImageOrder ParseScannedImageOrder(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        var parts = fileName.Split("-page-", StringSplitOptions.TrimEntries);
        if (parts.Length == 2 &&
            int.TryParse(parts[0], out var documentIndex) &&
            int.TryParse(parts[1], out var pageIndex))
        {
            return new(
                DocumentIndex: documentIndex,
                PageIndex: pageIndex,
                FilePath: filePath);
        }

        return new(
            DocumentIndex: int.MaxValue,
            PageIndex: int.MaxValue,
            FilePath: filePath);
    }

    public async Task SplitPdfPagesIntoImages(
        SplitPdfPagesArguments args,
        CancellationToken cancellationToken)
    {
        var sourceDb = new DocumentDb();
        var db = new UniquePathDocumentDb(sourceDb);
        var enumOptions = new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = true,
        };

        var relatedDocuments = new RelatedDocuments(db);

        var batch = new List<DocumentId>();
        foreach (var basePath in args.ScansPaths.Select(x => Path.GetFullPath(x)))
        {
            var basePathId = db.EnsureBasePath(new(basePath));

            foreach (var filePath in Directory.EnumerateFiles(basePath, "*.pdf", enumOptions))
            {
                var added = db.TryAddDocument(new()
                {
                    DocumentFormat = DocumentFormat.Pdf,
                    BasePath = basePathId,
                    FilePath = FilePath.CreateRelativeToBasePath(basePath, filePath),
                }, out var doc);
                _ = added;

                batch.Add(doc.Id);
            }
        }

        var relatedPaths = new RelatedPaths(db);

        BasePathId outputDirId;
        {
            var outputDir = Path.GetFullPath(args.OutputDir);
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, recursive: true);
            }
            Directory.CreateDirectory(outputDir);

            outputDirId = db.EnsureBasePath(new(outputDir));
        }

        var outputLock = new object();

        await Parallel.ForAsync(0, batch.Count, cancellationToken, async (i, cancellationToken) =>
        {
            DocumentId docId = batch[i];

            var doc = db.Get(docId);
            var name = doc.FilePath;
            RegisterOutput getImageName = (int pageNumber) =>
            {
                var fileName = $"{i}-page-{pageNumber}.png";
                lock (outputLock)
                {
                    var image = db.GetOrAddDocument(new()
                    {
                        BasePath = outputDirId,
                        DocumentFormat = Png,
                        FilePath = new(fileName),
                    });
                    relatedDocuments.Add(docId, image.Id);
                    return image.FullPath;
                }
            };

            var inputStream = doc.ReadStream();
            await PdfImageSplitter.SplitToImages(
                inputStream,
                getImageName,
                cancellationToken);

            // Requerying again, because the naming func adds files
            await doc.CloseReadStream(cancellationToken);
        });
    }

    public static DocumentFormat Png => new("png");
}


// For now just these fields
sealed class ThesisData
{
    public required Name StudentName;
    public string? RussianThesisName;
    public required string RomanianThesisName;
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
    public required string TesseractDataPath { get; set; }
}

readonly record struct ScannedImageOrder(
    int DocumentIndex,
    int PageIndex,
    string FilePath) : IComparable<ScannedImageOrder>
{
    public int CompareTo(ScannedImageOrder other)
    {
        var documentComparison = DocumentIndex.CompareTo(other.DocumentIndex);
        if (documentComparison != 0)
        {
            return documentComparison;
        }

        var pageComparison = PageIndex.CompareTo(other.PageIndex);
        return pageComparison != 0
            ? pageComparison
            : string.Compare(FilePath, other.FilePath, StringComparison.Ordinal);
    }
}
