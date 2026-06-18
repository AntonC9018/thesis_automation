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
    public IReadOnlyList<DocumentId> ImportPdfPaths(
        IReadOnlyList<string> inputPaths,
        BasePathTag basePathTag)
    {
        var result = new List<DocumentId>();
        foreach (var group in EnumeratePdfImportCandidates(inputPaths)
                     .GroupBy(x => x.BasePath))
        {
            var basePath = group.Key;
            var basePathId = db.EnsureBasePath(new()
            {
                BasePath = basePath,
                Tag = basePathTag,
            }).Id;

            foreach (var file in group.OrderBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                var doc = db.EnsureDocument(new()
                {
                    DocumentFormat = DocumentFormat1.Pdf,
                    FilePath = FilePath.CreateRelativeToBasePath(basePath: basePath, file.FilePath),
                    BasePath = basePathId,
                });
                result.Add(doc.Id);
            }
        }

        return result
            .OrderBy(x => x.Value)
            .ToArray();
    }

    public IReadOnlyList<DocumentId> ImportPngDirectory(string path)
    {
        var basePath = new BasePath(Path.GetFullPath(path));
        var basePathId = db.EnsureBasePath(new()
        {
            BasePath = basePath,
            Tag = BasePathTag.ScannedPng,
        }).Id;
        var ids = Directory
            .EnumerateFiles(basePath, searchPattern: "*.png")
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(x => db.EnsureDocument(new()
            {
                BasePath = basePathId,
                DocumentFormat = DocumentFormat1.Png,
                FilePath = FilePath.CreateRelativeToBasePath(basePath: basePath, x),
            }).Id)
            .OrderBy(x => x.Value)
            .ToArray();
        return ids;
    }

    public IReadOnlyList<DocumentId> GetDocumentsInBasePath(
        BasePathId basePathId,
        DocumentDatabase.DocumentFormat format)
    {
        return db.GetDocuments(basePathId)
            .Where(x => x.Format == format)
            .Select(x => x.Id)
            .OrderBy(x => x.Value)
            .ToArray();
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
