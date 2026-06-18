using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using CommandDotNet;
using DocumentDatabase;
using FmiWebsiteInterop.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using ScheduleLib.Core.Services;
using ScheduleLib.Theses.Parsing;
using SimpleName;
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

    private sealed class NothingNameRemapper : INameRemapper
    {
        public ScheduleLib.Parsing.Name RemapName(ScheduleLib.Parsing.Name name)
        {
            return name;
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

        var basePath = new BasePath(Path.GetFullPath(args.ScannedImagesPath));
        var images = Directory.EnumerateFiles(basePath, searchPattern: "*.png");
        var db = scope.ServiceProvider.GetRequiredService<IDocumentDb>();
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

            var inputStream = doc.ReadStream();
            await PdfImageSplitter.SplitToImages(
                inputStream,
                getImageName,
                cancellationToken);

            // Requerying again, because the naming func adds files
            await doc.CloseReadStream(cancellationToken);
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
