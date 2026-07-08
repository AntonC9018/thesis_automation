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

public readonly record struct RetiredKeyBatch<TKey>(
    IEnumerable<TKey> Keys);

public interface IFactRetirer
{
    // First, send a db request that edits all facts recursively in the db.
    // Second, modify the state of all facts that are loaded in memory.
    public Task RetireFactsByNaturalKey<TKey>(
        TaskExecutionContext context,
        FactDb factDb,
        IEnumerable<TKey> batch);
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
    Retired,
}

file readonly record struct InputDocumentData(
    Hash Hash,
    DateTimeOffset DocumentUpdatedAt);

public sealed class Helper(
    FactDb _factDb,
    DocumentDb _documents,
    DocumentImporter _importer,
    IFactLoader _factLoader,
    FactAdder _factAdder,
    IFactRetirer _factRetirer)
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
                FactCurrentness.Retired,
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

        var retiredDocuments = new List<DocumentId>();
        var restoredDocuments = new List<DocumentId>();

        foreach (var document in _documents.GetDocumentsWithType(importedDocumentTypes))
        {
            var factId = lookup.Get(document.Id);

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
                if (!factId.HasValue)
                {
                    return FactExistance.NotExisting;
                }
                var fact = _factDb.Get(factId.Value);
                var currentness = fact.CommonData.Currentness;
                return currentness switch
                {
                    FactCurrentness.Current => FactExistance.Current,
                    FactCurrentness.Retired => FactExistance.Retired,
                    _ => throw new UnreachableException(),
                };
            }

            var documentExistance = GetDocumentExistance();
            var factExistance = GetFactExistance();
            switch (factExistance, documentExistance)
            {
                case (FactExistance.Current or FactExistance.Retired, DocumentExistance.New):
                {
                    var err = new CurrentFactExistsForNewDocumentError(
                        document.Id,
                        factId.Value);
                    context.Errors.Add(err);
                    continue;
                }
                case (FactExistance.NotExisting or FactExistance.Retired, DocumentExistance.New):
                {
                    break;
                }
                case (FactExistance.Current, DocumentExistance.NotExisting):
                {
                    retiredDocuments.Add(document.Id);
                    break;
                }
                case (FactExistance.NotExisting, DocumentExistance.New or DocumentExistance.Existing):
                {
                    var data = await GetData();
                    AddFact(data);
                    break;
                }
                case (FactExistance.Current or FactExistance.Retired, DocumentExistance.Existing):
                {
                    var data = await GetData();
                    bool matchesExisting = MatchesExistingFact(data);
                    if (!matchesExisting)
                    {
                        AddFact(data);
                        continue;
                    }

                    if (factExistance == FactExistance.Retired)
                    {
                        restoredDocuments.Add(document.Id);
                    }
                    break;
                }
            }

            bool MatchesExistingFact(InputDocumentData data)
            {
                var fact = _factDb.Get(factId.Value).Data;
                var currentData = (fact.Version, fact.DocumentUpdatedAt);
                if (data.Hash != currentData.Version)
                {
                    return false;
                }
                if (data.DocumentUpdatedAt != currentData.DocumentUpdatedAt)
                {
                    return false;
                }
                return true;
            }

            async Task<InputDocumentData> GetData()
            {
                var fileInfo = new FileInfo(document.FullPath);
                // TODO: Does parallelizing this do anything?
                await using var stream = document.OpenReadStream();
                var hash = new Hash(stream);
                return new(hash, fileInfo.LastWriteTimeUtc);
            }
            void AddFact(InputDocumentData data)
            {
                var newFact = new InputDocumentFact
                {
                    DocumentId = document.Id,
                    DocumentUpdatedAt = data.DocumentUpdatedAt,
                    Version = data.Hash,
                };
                _factAdder.Add(_factDb, newDocumentsCreation, newFact);
            }
        }

        await _factRetirer.RetireFactsByNaturalKey(
            context,
            _factDb,
            retiredDocuments);

        var invalidatedIds = await Functionality.InvalidateFacts(context, _factLoader, _factDb);
    }
}
