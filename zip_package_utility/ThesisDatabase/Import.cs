using DocumentDatabase;

public readonly record struct FileSystemEntryDoesNotExist(string Path);

public static class DocumentImportHelper
{
    extension (TaskExecutionContext context)
    {
        public List<DocumentId> ImportRecursive(
            string inputPath,
            BasePathTag basePathTag,
            DocumentFormat1 format = default)
        {
            return context.ImportRecursive([inputPath], basePathTag, format);
        }

        public List<DocumentId> ImportRecursive(
            IReadOnlyList<string> inputPaths,
            BasePathTag basePathTag,
            DocumentFormat1 format = default)
        {
            if (format == default)
            {
                format = basePathTag switch
                {
                    BasePathTag.ScannedPdf => DocumentFormat1.Pdf,
                    BasePathTag.ThesisPdf => DocumentFormat1.Pdf,
                    BasePathTag.Formular => DocumentFormat1.Docx,
                    BasePathTag.ZipPackage => DocumentFormat1.Zip,
                    BasePathTag.Aviz => DocumentFormat1.Docx,
                    BasePathTag.AntiplagiatReports => DocumentFormat1.Pdf,
                    _ => throw new NotSupportedException(),
                };
            }

            var result = new List<DocumentId>();
            foreach (var group in context.EnumerateImportGroups(inputPaths, format))
            {
                var basePathId = context.Documents.EnsureBasePath(new()
                {
                    BasePath = group.BasePath,
                    Tag = basePathTag,
                }).Id;

                foreach (var file in group.FilePaths)
                {
                    bool added = context.Documents.TryAddDocument(new()
                    {
                        DocumentFormat = format,
                        FilePath = FilePath.CreateRelativeToBasePath(basePath: group.BasePath, file),
                        BasePath = basePathId,
                    }, out var doc);
                    if (added)
                    {
                        result.Add(doc.Id);
                    }
                }
            }
            return result;
        }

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
                    yield return new(
                        IsFile: true,
                        BasePath: BasePath.Null,
                        FilePaths: [fullPath]);
                    continue;
                }

                if (!Directory.Exists(fullPath))
                {
                    context.Errors.Add(new FileSystemEntryDoesNotExist(fullPath));
                    continue;
                }

                var basePath = new BasePath(fullPath);
                var files = Directory.EnumerateFiles(fullPath, searchPattern: $"*.{importedFileFormat}", enumOptions);
                yield return new(
                    IsFile: false,
                    basePath,
                    files);
            }
        }

        public List<DocumentId> ImportScannedPngDirectory(string path)
        {
            return context.ImportRecursive([path], BasePathTag.ScannedImage, DocumentFormat1.Png);
        }
    }

    private readonly record struct ImportGroup(
        bool IsFile,
        BasePath BasePath,
        IEnumerable<string> FilePaths)
    {
    }

    extension (IDocumentDb db)
    {
        public IEnumerable<DocumentId> GetDocumentsInBasePath(
            BasePathId basePathId,
            DocumentFormat1 format)
        {
            return db.GetDocuments(basePathId)
                .Where(x => x.Format == format)
                .Select(x => x.Id);
        }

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
            var ret = db.EnsureBasePath(new()
            {
                BasePath = new(fullPath),
                Tag = tag,
            }).Id;
            return ret;
        }
    }
}
