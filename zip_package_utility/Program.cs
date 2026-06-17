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
        var images = Directory.EnumerateFiles(args.ScannedImagesPath, searchPattern: "*.png");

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
        var serialized = JsonSerializer.Serialize(resultDict, options: options);
        Console.WriteLine(serialized);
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
