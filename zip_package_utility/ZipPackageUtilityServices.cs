using DocumentDatabase;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using ThesisReview.Common;

public static class ZipPackageUtilityServices
{
    public static IServiceCollection Register(IServiceCollection services)
    {
        services.AddSingleton<UniquePathDocumentDb>();
        services.AddSingleton<DocumentDb>();
        services.AddSingleton<IDocumentDb>(sp => sp.GetRequiredService<UniquePathDocumentDb>());
        services.AddSingleton<RelatedDocuments>();
        services.AddSingleton<RelatedPaths>();

        services.AddSingleton<DocumentImportService>();
        services.AddSingleton<OutputBasePathService>();
        services.AddSingleton<ScannedPdfImageSplitter>();
        services.AddSingleton<ScannedImageDataLookup>();
        services.AddSingleton<ImageStudentLookup>();
        services.AddSingleton<PackageStudentLookup>();
        services.AddSingleton<StudentPackageWriter>();
        services.AddSingleton<ClassifiedPageStudentAssignmentService>();

        services.AddTransient<ScannedThesisDocumentsRecognizer>();
        services.AddSingleton<LimitedPool<ScannedThesisDocumentsRecognizer>>();
        services.AddSingleton<PooledObjectPolicy<ScannedThesisDocumentsRecognizer>, RecognizerPoolPolicy>();
        services.AddOptions<LimitedPoolSettings<ScannedThesisDocumentsRecognizer>>().Configure(opts =>
        {
            opts.Count = 8;
        });
        services.AddScoped<ScannedThesisDocumentClassifier>();
        return services;
    }
}

public sealed class DocumentImportService(IDocumentDb db)
{
    public DocumentId[] ImportRecursive(
        IReadOnlyList<string> inputPaths,
        BasePathTag basePathTag,
        DocumentFormat1 format)
    {
        var result = new List<DocumentId>();
        foreach (var group in EnumerateImportGroups(inputPaths, format))
        {
            var basePathId = db.EnsureBasePath(new()
            {
                BasePath = group.BasePath,
                Tag = basePathTag,
            }).Id;

            foreach (var file in group.FilePaths)
            {
                var doc = db.EnsureDocument(new()
                {
                    DocumentFormat = format,
                    FilePath = FilePath.CreateRelativeToBasePath(basePath: group.BasePath, file),
                    BasePath = basePathId,
                });
                result.Add(doc.Id);
            }
        }

        return result
            .OrderBy(x => x.Value)
            .ToArray();
    }

    public DocumentId[] ImportScannedPngDirectory(string path)
    {
        return ImportRecursive([path], BasePathTag.ScannedPng, DocumentFormat1.Png);
    }

    public DocumentId[] GetDocumentsInBasePath(
        BasePathId basePathId,
        DocumentFormat1 format)
    {
        return db.GetDocuments(basePathId)
            .Where(x => x.Format == format)
            .Select(x => x.Id)
            .OrderBy(x => x.Value)
            .ToArray();
    }

    private readonly record struct ImportGroup(
        BasePath BasePath,
        IEnumerable<string> FilePaths);

    private IEnumerable<ImportGroup> EnumerateImportGroups(
        IEnumerable<string> inputPaths,
        DocumentFormat1 importedFileFormat)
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
                    FilePaths: []);
                continue;
            }

            if (!Directory.Exists(fullPath))
            {
                Console.WriteLine($"PDF input path skipped because it does not exist: {fullPath}");
                continue;
            }

            var basePath = new BasePath(fullPath);
            var files = Directory.EnumerateFiles(fullPath, searchPattern: $"*.{importedFileFormat}", enumOptions);
            yield return new(basePath, files);
        }
    }
}

public sealed class OutputBasePathService(IDocumentDb db)
{
    public BasePathId EnsureOutputBasePath(
        string path,
        BasePathTag tag,
        bool clean)
    {
        var fullPath = Path.GetFullPath(path);
        if (clean && Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive: true);
        }

        Directory.CreateDirectory(fullPath);
        return db.EnsureBasePath(new()
        {
            BasePath = new(fullPath),
            Tag = tag,
        }).Id;
    }
}
