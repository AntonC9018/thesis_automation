using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.RegularExpressions;
using DocumentDatabase;
using ScheduleLib.Helper;
using ThesisReview;

namespace FactDatabase.Usage;

public interface IRunIdProvider
{
    RunId RunId { get; }
}

public sealed class FactAdder(
    IRunIdProvider _runIdProvider) 
{
    private readonly RunId _runId = _runIdProvider.RunId;

    public void Add<T>(FactDb factDb, Creation creation, T factData)
    {
        factDb.Add<T>(new(
            common: new()
            {
                CreatedAt = DateTimeOffset.UtcNow,
                Creation = creation,
                RunId = _runId,
                // N/A
                InputDependenciesHash = new Hash(),
                // Should this hash the ids?
                FullContentHash = Hash.GetFullFactHash(factData),
            },
            factData));
    }
}

public sealed class RuleAnchorAttribute
{
    // By default -- ClassName.
    public string? RuleName { get; set; }
}


// TODO: Implementing this is pretty easy.
public interface ILinearLookup<T>
{
    // Should throw if it's not in sorted order
    // Should skip until the given item.
    public bool TryConsume(T item);
}

public static class LinearLookupHelper
{
    public static ILinearLookup<DocumentId> ToLinearLookup(
        this SortedDocuments sortedDocuments)
    {
        throw new InvalidOperationException();
    }
}

public readonly record struct CurrentFactExistsForNewDocumentError(
    DocumentId Document,
    FactId Fact);

file enum DocumentExistance
{
    New,
    Existing,
    NotExisting,
}

file enum FactExistance
{
    NotExisting,
    Current,
    Suspended,
}

file readonly record struct InputDocumentData(
    Hash Hash,
    DateTimeOffset DocumentUpdatedAt);

// Has to be a class, because otherwise the hash won't be saved.
// Is there a better way to implement this abstraction?
file sealed class LazyInputDocumentData(
    DocumentAccessor _document,
    CancellationToken _cancellationToken)
{
    public async ValueTask<InputDocumentData> GetAll()
    {
        return new()
        {
            DocumentUpdatedAt = GetDocumentUpdatedAt(),
            Hash = await GetHash(),
        };
    }

    private Hash _hash;
    public async ValueTask<Hash> GetHash()
    {
        if (_hash != default)
        {
            return _hash;
        }
        await using var stream = _document.OpenReadStream();
        var hash = await Hash.From(stream, _cancellationToken);
        _hash = hash;
        return hash;
    }

    private FileInfo? _fileInfo;
    public DateTimeOffset GetDocumentUpdatedAt()
    {
        _fileInfo ??= new FileInfo(_document.FullPath);
        return _fileInfo.LastWriteTimeUtc;
    }
}

public sealed class FactUpdateBatchBuilder()
{
    public void SetCreation(Creation creation) => throw new NotImplementedException();
    public void SetSuspensionCause(SuspensionCauseTag tag) => throw new NotImplementedException();
    public void NewFact<TFact>(TFact fact) => throw new NotImplementedException(); 
    public void RestoreKey<TKey>(TKey key) => throw new NotImplementedException();
    // public void RetireKey(TKey key) => throw new NotImplementedException();
    public void SuspendKey<TKey>(TKey key) => throw new NotImplementedException();
    public FactUpdateBatch Build() => throw new NotImplementedException();
}

public sealed class FactUpdateBatch();
public sealed class FactBatchUpdateExecutionResult();

public interface IFactBatchExecutor
{
    public Task<FactBatchUpdateExecutionResult> Run(
        TaskExecutionContext context,
        FactUpdateBatch batch);
}

public sealed class Helper(
    FactDb _factDb,
    DocumentDb _documents,
    DocumentImporter _importer,
    IFactLoader _factLoader,
    IFactBatchExecutor _factBatchExecutor)
{
    public async Task LoadDocuments(
        TaskExecutionContext context)
    {
        var importedDocumentTypes = EnumBitArray.Create([
            DocumentType.ScannedPdf,
            DocumentType.ThesisPdf,
            // Image might be manually added and later classified.
            DocumentType.ScannedImage, 
            // Same thing here.
            DocumentType.ScannedDocumentPackage,
        ]);

        var docsLoadTask = _importer.ImportAll(context, importedDocumentTypes);
        var factLoadTask = _factLoader.Load(
            context, 
            _factDb, 
            typeof(InputDocumentFact),
            [
                FactCurrentness.Current,
                FactCurrentness.Suspended,
            ]);
        var newDocuments = (await docsLoadTask).ToLinearLookup();
        await factLoadTask;

        var newDocumentsCreation = new Creation(
            RuleName: new("new-documents"),
            RuleVersion: new("1"),
            Mode: CreationMode.Procedural);

        var lookup = _factDb.Lookup
            .ByNaturalKey<DocumentId>()
            .ForFactType<InputDocumentFact>();

        var builder = new FactUpdateBatchBuilder();
        builder.SetSuspensionCause(new SuspensionCauseTag("document missing from file system"));

        foreach (var document in _documents.GetDocumentsWithType(importedDocumentTypes))
        {
            var factId = lookup.Get(document.Id);
            var fact = _factDb.Get(factId);

            var documentExistance = GetDocumentExistance();
            var factExistance = GetFactExistance();
            switch (factExistance, documentExistance)
            {
                case (FactExistance.Current or FactExistance.Suspended, DocumentExistance.New):
                {
                    var err = new CurrentFactExistsForNewDocumentError(
                        document.Id,
                        factId.Value);
                    context.Errors.Add(err);
                    continue;
                }
                case (FactExistance.NotExisting or FactExistance.Suspended, DocumentExistance.NotExisting):
                {
                    break;
                }
                case (FactExistance.Current, DocumentExistance.NotExisting):
                {
                    builder.SuspendKey(document.Id);
                    break;
                }
                case (FactExistance.NotExisting, DocumentExistance.New or DocumentExistance.Existing):
                {
                    var data = await GetData().GetAll();
                    AddFact(data);
                    break;
                }
                case (FactExistance.Current or FactExistance.Suspended, DocumentExistance.Existing):
                {
                    var data = GetData();
                    bool matchesExisting = await MatchesExistingFact(data);
                    if (!matchesExisting)
                    {
                        AddFact(await data.GetAll());
                        continue;
                    }

                    if (factExistance == FactExistance.Suspended)
                    {
                        builder.RestoreKey(document.Id);
                    }
                    break;
                }
            }

            DocumentExistance GetDocumentExistance()
            {
                var isNewDocument = newDocuments.TryConsume(document.Id);
                bool documentExists = document.CheckExists();
                return (isNewDocument, documentExists) switch
                {
                    (_, false) => DocumentExistance.NotExisting,
                    (true, true) => DocumentExistance.New,
                    (false, true) => DocumentExistance.Existing,
                };
            }

            FactExistance GetFactExistance()
            {
                if (!fact.HasValue)
                {
                    return FactExistance.NotExisting;
                }
                var currentness = fact.Value.CommonData.Currentness;
                return currentness switch
                {
                    FactCurrentness.Current => FactExistance.Current,
                    FactCurrentness.Suspended => FactExistance.Suspended,
                    _ => throw new UnreachableException(),
                };
            }

            LazyInputDocumentData GetData()
            {
                return new(
                    document,
                    context.CancellationToken);
            }

            async ValueTask<bool> MatchesExistingFact(LazyInputDocumentData data)
            {
                var f = fact.Value.Data;
                var currentData = (f.Version, f.DocumentUpdatedAt);
                if (data.GetDocumentUpdatedAt() != currentData.DocumentUpdatedAt)
                {
                    return false;
                }
                if ((await data.GetHash()) != currentData.Version)
                {
                    return false;
                }
                return true;
            }

            void AddFact(InputDocumentData data)
            {
                var newFact = new InputDocumentFact
                {
                    DocumentId = document.Id,
                    DocumentUpdatedAt = data.DocumentUpdatedAt,
                    Version = data.Hash,
                };
                builder.NewFact(newFact);
            }
        }

        await _factBatchExecutor.Run(
            context,
            builder.Build());

        var invalidatedIds = await Functionality.InvalidateFacts(context, _factLoader, _factDb);
    }
}
