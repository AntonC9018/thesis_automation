namespace ThesisReview;

using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib;
using ScheduleLib.Helper;

public readonly record struct FileSystemEntryDoesNotExist(string Path);
public readonly record struct SortedDocuments(List<DocumentId> Ids)
{
    public bool HasValue => Ids != null;

    public static implicit operator DocumentBatch(SortedDocuments docs)
    {
        return new(docs.Ids);
    }

    public List<DocumentId>.Enumerator GetEnumerator() => Ids.GetEnumerator();
}


internal struct SortedDocumentsBuilder()
{
    private List<DocumentId> _storage = new();
    private bool _isSorted = true;

    public void Add(DocumentId doc)
    {
        if (!WillBeSortedAfterAdding(doc))
        {
            _isSorted = false;
        }
        _storage.Add(doc);
    }

    private readonly bool WillBeSortedAfterAdding(DocumentId id)
    {
        if (_storage.Count == 0)
        {
            return true;
        }
        var last = _storage[^1];
        if (id.CompareTo(last) > 0)
        {
            return true;
        }
        return false;
    }

    public void AddSorted(DocumentId id)
    {
        if (!WillBeSortedAfterAdding(id))
        {
            throw new ArgumentException(
                "Inserting this id would break the sortedness property",
                nameof(id));
        }
        
        _storage.Add(id);
    }

    public SortedDocuments Build()
    {
        if (!_isSorted)
        {
            _storage.Sort();
        }
        var ret = new SortedDocuments(_storage);
        // Can't keep building it.
        _storage = null!;
        return ret;
    }
}

public struct ImportResultBuilder()
{
    private SortedDocumentsBuilder _new = new();
    private SortedDocumentsBuilder _updated = new();

    public void AddNew(DocumentId id) => _new.Add(id);
    public void AddNewSorted(DocumentId id) => _new.AddSorted(id);
    public void AddUpdated(DocumentId id) => _updated.Add(id);
    public void AddUpdatedSorted(DocumentId id) => _updated.AddSorted(id);
    public ImportResult Build()
    {
        var new_ = _new.Build();
        var updated = _updated.Build();
        return new(
            New: new_,
            Updated: updated);
    }
}

public readonly record struct ImportResult(
    SortedDocuments New,
    SortedDocuments Updated)
{
    // NOTE: returns an ordered enumerable
    public IEnumerable<DocumentId> NewOrUpdated => 
        New.Ids.MergeSorted(Updated.Ids, MergeDuplicateBehavior.Fail);

    public bool HasValue => New.HasValue;
}

// public sealed class BasePathsDataLoader
//     : BatchDataLoader<EnumBitArray<BasePathTag>, List<BasePathId>>
// {
//     protected override Task<IReadOnlyDictionary<EnumBitArray<BasePathTag>, BasePathId>> LoadBatchAsync(
//         IReadOnlyList<EnumBitArray<BasePathTag>> keys,
//         CancellationToken cancellationToken)
//     {
//         var commonKey = 
//     }
// }


public readonly record struct RemoteBasePathId(int Value);
public sealed class BasePathIdRemapping
{
    // We just assume these are the same right now.
    public RemoteBasePathId Map(BasePathId id) => new(id.Value);
    public BasePathId Map(RemoteBasePathId id) => new(id.Value);
}

public readonly record struct RemoteDocumentId(int Value);
public sealed class DocumentIdRemapping
{
    public RemoteDocumentId Map(DocumentId id) => new(id.Value);
    public DocumentId Map(RemoteDocumentId id) => new(id.Value);
}

#if false
public readonly record struct RemoteDocument(
    RemoteDocumentId Id,
    // TODO: RemoveDocumentData
    RequiredDocumentData Data)
{
}

public sealed class DocumentIdRemapping(
    UniquePathDocumentDb _db)
{
    private readonly Dictionary<DocumentId, RemoteDocumentId> _mapping = new();
    private readonly Dictionary<RemoteDocumentId, DocumentId> _reverseMapping = new();

    private void GrowToAdditionalSize(int count)
    {
        _mapping.EnsureCapacity(_mapping.Count + count);
        _reverseMapping.EnsureCapacity(_reverseMapping.Count + count);
    }

    private void Add(RemoteDocumentId a, DocumentId b) => Add(b, a);

    private void Add(DocumentId a, RemoteDocumentId b)
    {
        _mapping.Add(a, b);
        _reverseMapping.Add(b, a);
    }

    // The mapping should always exist, otherwise the data was loaded incorrectly.
    // Unless we allow some data to not be fully loaded, 
    // in which case we want a special DocumentId value for that.
    public DocumentId Map(RemoteDocumentId id) => _reverseMapping[id];
    
    // Unmapped values are either things loaded at the start,
    // in which case they wouldn't be unmapped,
    // or things added locally but not committed, in which case that's a logical error.
    public RemoteDocumentId Map(DocumentId id) => _mapping[id];
    
    // the local db is going to be in some state
    // when we load, some new ids are going to come with some new data
    // we have to incorporate this.
    // the unique identifying thing about the documents is their base path + 
    // NOTE: 
    // This idea is not really required here, because there are no circular relations.
    // If we were to load a DocumentDependencies sort of table, it would first need to first
    // reserve all the objects and then fill the with data (while remapping the ids)
    // TODO:
    // It also needs to know which object to update.
    // For this we need to keep track of the documents changed locally.
    public void Reserve(List<(RemoteDocumentId Id, DocumentIdentity Identity)> documents)
    {
        var newDocuments = documents
            .Where(x => _db.GetByFilePath(x.Identity) == null)
            .ToList();
        var count = newDocuments.Count;
        var reservedIds = _db.Source.ReserveDocuments(count).GetEnumerator();
        GrowToAdditionalSize(count);

        for (int i = 0; i < count; i++)
        {
            bool moved = reservedIds.MoveNext();
            if (!moved)
            {
                Debug.Fail("Should have had enough ids");
            }
            var remoteId = documents[i].Id;
            var localId = reservedIds.Current;
            Add(localId, remoteId);
        }
    }

    public void Accept(List<RemoteDocument> documents)
    {
        var db = _db.Source;
        foreach (var x in documents)
        {
            var id = Map(x.Id);
            db.InitializeDocument(id, x.Data);
        }
    }
}
#endif

// public sealed class DocumentsDataLoader(IDocumentDb _db)
//     : BatchDataLoader<EnumBitArray<DocumentType>, ImportResult>
// {
//     protected override Task<IReadOnlyDictionary<EnumBitArray<DocumentType>, ImportResult>> LoadBatchAsync(
//         IReadOnlyList<EnumBitArray<DocumentType>> keys,
//         CancellationToken cancellationToken)
//     {
//     }
// }

public sealed class BasePathsLoader
{
    // Doesn't save it itself, just loads, so the context should be a parameter
    // and this will be a singleton.
    public async Task LoadAll(
        TaskExecutionContext context,
        EnumBitArray<BasePathTag> tags)
    {
        _ = context;
        _ = tags;
        return;
    }
}

public sealed class DocumentLoader
{
    public async Task LoadAll(
        TaskExecutionContext context,
        EnumBitArray<DocumentType> tags)
    {
        _ = context;
        _ = tags;
        return;
    }
}

public readonly struct SetDirtyResult(List<DocumentId> _result)
{
    public IEnumerable<DocumentId> New => _result;
}

public sealed class DirtyDocumentService
{
    public SetDirtyResult SetDirtyRecursively(
        TaskExecutionContext context,
        IEnumerable<DocumentId> dirtyDocuments)
    {
        var dependencies = context.DataService<IReadDocumentDependencies>();
        var dirtyDb = context.DataService<DirtyDocumentsDb>();
        var newDirty = new List<DocumentId>();
        var queue = new Queue<DocumentId>();

        foreach (var x in dirtyDocuments)
        {
            Iter(x);
        }
        while (queue.TryDequeue(out var x))
        {
            Iter(x);
        }
        return new(newDirty);

        void Iter(DocumentId id)
        {
            if (!dirtyDb.SetDirty(id))
            {
                return;
            }
            newDirty.Add(id);
            foreach (var depId in dependencies.GetDependents(id))
            {
                if (!dirtyDb.GetDirty(depId))
                {
                    queue.Enqueue(depId);
                }
            }
        }
    }
}

public sealed class DocumentImporter(
    BasePathsLoader _basePathsLoader,
    DocumentLoader _documentLoader,
    DirtyDocumentService _dirtyDocuments)
{
    public async Task<SparseArray<DocumentType, ImportResult>> ImportAll(
        TaskExecutionContext context,
        EnumBitArray<DocumentType> documentTypes)
    {
        var basePathTags = documentTypes.PossibleBasePathTags();
        
        // TODO: Should be queued up and not awaited, dataloader-style.
        var pathLoadTask = _basePathsLoader.LoadAll(context, basePathTags);
        var documentLoadTask = _documentLoader.LoadAll(context, documentTypes);
        await pathLoadTask;
        await documentLoadTask;

        // var documents = context.Documents.GetDocumentsWithType(documentTypes);
        using var arr = OneForEach.Enum<DocumentType>().RentArray<ImportResultBuilder>();
        foreach (var dt in documentTypes)
        {
            arr[dt] = new();
        }

        var importResult = context.ImportAllBasePaths(documentTypes);

        var newDirtyDocuments = _dirtyDocuments.SetDirtyRecursively(
            context,
            importResult.NewOrUpdated);
        // Going to be processing all dirty documents anyway.
        _ = newDirtyDocuments;

        // Produce output.
        {
            var db = context.Documents;
            foreach (var docId in importResult.New)
            {
                var doc = db.Get(docId);
                Debug.Assert(documentTypes.Contains(doc.DocumentType));
                arr[doc.DocumentType].AddNewSorted(docId);
            }
            foreach (var docId in importResult.Updated)
            {
                var doc = db.Get(docId);
                Debug.Assert(documentTypes.Contains(doc.DocumentType));
                arr[doc.DocumentType].AddUpdatedSorted(docId);
            }
            var ret = new SparseArray<DocumentType, ImportResult>(documentTypes.SetCount);
            foreach (var dt in documentTypes)
            {
                var result = arr[dt].Build();
                ret.Add(dt, result);
            }
            return ret;
        }
    }
}

public static class DocumentImportHelper
{
    extension (TaskExecutionContext context)
    {
        internal ImportResult ImportAllBasePaths(EnumBitArray<DocumentType> documentTypes)
        {
            var builder = new ImportResultBuilder();
            var consideredTags = new EnumBitArray<BasePathTag>(documentTypes.AsUnsized());
            foreach (var basePath in context.Documents.Source.GetBasePaths())
            {
                var tag = basePath.Tag;
                if (!consideredTags.Contains(tag))
                {
                    continue;
                }
                var documentType = tag.PossibleDocumentTypes().GetFirstSet()!.Value;
                var path = basePath.BasePath;
                var filePaths = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);
                var config = new FileConfig(documentType)
                {
                    BasePath = basePath.BasePath,
                    BasePathId = basePath.Id
                };
                foreach (var file in filePaths)
                {
                    context.Add(ref builder, config.File(file));
                }
            }
            return builder.Build();
        }

        internal ImportResult ImportRecursive(
            string inputPath,
            DocumentType documentType,
            BasePathTag basePathTag,
            DocumentFormat1 format = default)
        {
            return context.ImportRecursive(
                [inputPath],
                documentType,
                basePathTag,
                format);
        }

        internal ImportResult ImportRecursive(
            IReadOnlyList<string> inputPaths,
            DocumentType documentType,
            BasePathTag basePathTag = default,
            DocumentFormat1 format = default)
        {
            if (format == default)
            {
                format = documentType switch
                {
                    DocumentType.ScannedPdf => DocumentFormat1.Pdf,
                    DocumentType.ThesisPdf => DocumentFormat1.Pdf,
                    DocumentType.Formular => DocumentFormat1.Docx,
                    DocumentType.ScannedDocumentPackage => DocumentFormat1.Zip,
                    DocumentType.Aviz => DocumentFormat1.Docx,
                    DocumentType.AntiplagiatReport => DocumentFormat1.Pdf,
                    _ => throw new NotSupportedException(),
                };
            }
            if (basePathTag == default)
            {
                basePathTag = documentType.AsBasePathTag();
            }
            else
            {
                var types = EnumBitArrayBuilder.Create([documentType]);
                if (!types.PossibleBasePathTags().Contains(basePathTag))
                {
                    throw new ArgumentException(
                        "Value incompatible with the document type passed in",
                        nameof(basePathTag));
                }
            }

            var builder = new ImportResultBuilder();
            foreach (var group in context.EnumerateImportGroups(inputPaths, format))
            {
                var config = new FileConfig(documentType, format);
                context.SetBasePath(ref config, basePathTag, group);
                foreach (var file in group.FilePaths)
                {
                    context.Add(ref builder, config.File(file));
                }
            }
            return builder.Build();
        }

        private void SetBasePath(
            ref FileConfig config,
            BasePathTag basePathTag,
            ImportGroup group)
        {
            if (group.IsFile)
            {
                return;
            }
            config.BasePathId = context.Documents.EnsureBasePath(new()
            {
                BasePath = group.BasePath,
                Tag = basePathTag,
            }).Id;
            config.BasePath = group.BasePath;
        }

        private void Add(
            ref ImportResultBuilder builder,
            in RequiredDocumentData data)
        {
            bool added = context.Documents.TryAddDocument(data, out var doc);
            if (added)
            {
                builder.AddNew(doc.Id);
            }
            // TODO: Add check for when it's updated.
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
                // TODO: Consider paths relative to some known path.
                var fullPath = Path.GetFullPath(inputPath);
                if (File.Exists(fullPath))
                {
                    yield return ImportGroup.File(fullPath);
                    continue;
                }

                if (!Directory.Exists(fullPath))
                {
                    context.Errors.Add(new FileSystemEntryDoesNotExist(fullPath));
                    continue;
                }

                var basePath = new BasePath(fullPath);
                var files = Directory.EnumerateFiles(fullPath, searchPattern: $"*.{importedFileFormat}", enumOptions);
                ImportGroup.FilesInDirectory(basePath, files);
            }
        }

        public BasePathId FindOutputPath(BasePathTag tag)
        {
            var basePaths = context.Documents.Source.GetBasePaths();
            var ret = basePaths.First(x => x.Tag == tag).Id;
            return ret;
        }
    }

    internal struct FileConfig
    {
        public BasePathId BasePathId = BasePathId.None;
        public BasePath BasePath = BasePath.Null;
        public DocumentType DocumentType;
        public DocumentFormat1 DocumentFormat = default;

        public FileConfig(
            DocumentType documentType,
            DocumentFormat1 format = default)
        {
            DocumentFormat = format;
            DocumentType = documentType;
        }

        public RequiredDocumentData File(string filePath)
        {
            var format = DocumentFormat;
            if (format == default)
            {
                format = DocumentFormat1.InferFromFilePath(filePath);
            }
            var filePath1 = FilePath.CreateRelativeToBasePath(BasePath, filePath);
            return new RequiredDocumentData
            {
                BasePath = BasePathId,
                DocumentType = DocumentType,
                DocumentFormat = format,
                FilePath = filePath1,
            };
        }
    }

    private readonly record struct ImportGroup(
        BasePath BasePath,
        IEnumerable<string> FilePaths)
    {
        public static ImportGroup File(string file) => new(BasePath.Null, [file]);
        public static ImportGroup FilesInDirectory(
            BasePath basePath,
            IEnumerable<string> filePaths)
        {
            return new(basePath, filePaths);
        }

        public bool IsFile => !BasePath.HasValue;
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

        public IEnumerable<DocumentAccessor> GetDocumentsWithType(
            EnumBitArray<DocumentType> type)
        {
            return db
                .GetDocuments()
                .Where(x => type.Contains(x.DocumentType));
        }
    }
}

public static class DitryDocumentExtensions
{
    extension (DirtyDocumentsDb db)
    {
        public static IEnumerable<DocumentId> GetDirtyDocumentsWithType(
            DocumentDb documents,
            DocumentType type)
        {
            var dirty = documents.GetDocumentsWithType([DocumentType.ThesisPdf])
                .Where(x => db.GetDirty(x.Id))
                .Select(x => x.Id);
            return dirty;
        }
    }
}
