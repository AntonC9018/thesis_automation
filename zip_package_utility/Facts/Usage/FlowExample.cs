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

public interface IFactSuspender
{
    // First, send a db request that edits all facts recursively in the db.
    // Second, modify the state of all facts that are loaded in memory.
    public Task SuspendKeys<TKeyComponent>(
        TaskExecutionContext context,
        FactDb factDb,
        SuspensionCauseTag causeTag,
        IEnumerable<TKeyComponent> batch);
}

public readonly record struct SuspensionCauseTag(string Value);

file readonly record struct SuspensionItem(SuspensionCauseTag CauseTag, ISelectionBindingDefinition Binding);
file struct SuspensionLevelBuilder()
{
    private List<SuspensionItem>? _values;

    public void Add(SuspensionCauseTag cause, ISelectionBindingDefinition binding)
    {
        (_values ??= new()).Add(new(cause, binding));
    }
    public readonly bool IsEmpty => _values is null;
    public SuspensionLevel Build() => new(_values!);
}

file readonly record struct SuspensionLevel(List<SuspensionItem> Values);

file readonly record struct SuspensionPlan(
    List<SuspensionLevel> Levels,
    (Type Type, IFieldModel AffectedField)[] FirstAffected);

public sealed class FactSuspender : IFactSuspender
// Could take this in an cache stuff (FactDbModel _model)
{
    private SuspensionPlan CreatePlan(
        Type keyComponentType)
    {
    }

    public async Task SuspendKeys<TKeyComponent>(
        TaskExecutionContext context,
        FactDb factDb,
        SuspensionCauseTag suspensionCauseTag,
        IEnumerable<TKeyComponent> batch)
    {
        var model = factDb.Model;
        var firstAffected = factDb.Model.FactTypes.Select(
            x => (Type: x, AffectedField: x.NaturalKey.Fields.FirstOrDefault(
                    f => f.ClrType == typeof(TKeyComponent))))
            .Where(x => x.AffectedField != null)
            .ToArray();
        if (firstAffected.Length == 0)
        {
            throw new InvalidOperationException("No fact type would ever get affected by this!");
        }
        var firstAffectedFactTypes = firstAffected.Select(x => x.Type).ToHashSet();

        // Optionals are processed normally.
        var alreadyIncludedBindings = new HashSet<ISelectionBindingDefinition>();
        var levels = new List<SuspensionLevel>();
        var allBindings = model.Bindings;
        {
            var level = new SuspensionLevelBuilder();
            foreach (var b in allBindings)
            {
                if (!firstAffectedFactTypes.Contains(b.Provider.ProviderType.Type))
                {
                    continue;
                }
                if (alreadyIncludedBindings.Add(b))
                {
                    level.Add(new("suspended-by-key"), b);
                }
            }
            if (level.IsEmpty)
            {
                return;
            }
            levels.Add(level.Build());
        }

        while (true)
        {
            var level = new SuspensionLevelBuilder();
            var consumerTypes = new HashSet<FactTypeInfo>();
            foreach (var it in levels[^1].Values)
            {
                consumerTypes.Add(it.Binding.Consumer.ConsumerType.Type);
            }

            foreach (var b in allBindings.GetByProviderTypes(consumerTypes))
            {
                if (!alreadyIncludedBindings.Add(b))
                {
                    continue;
                }
                level.Add(new("provider-suspended-cascade"), b);
            }

            if (level.IsEmpty)
            {
                break;
            }

            levels.Add(level.Build());
        }

        
        // TODO: This should be put in a temp table, don't store causes that aren't used.
        // TODO: Remove causes that aren't referenced after suspensions are lifted.
        // TODO: Maybe just store the cause inline? I guess that makes more sense.
        // new_suspension_causes = SELECT key..., id FROM (
        //     BULK INSERT INTO fact_suspension_cause(key_removed, tag, created_at)
        //     VALUES ($(encode(batch.Value)) AS key..., $suspensionCauseTag, current_time)

        // CREATE TEMP TABLE current_suspended(ord, fact_id, cause_id);

        // First level:
        // CREATE TEMP TABLE new_suspended(ord, fact_id, cause_id);

        // INSERT INTO new_suspended(fact_id, cause_id)
        // SELECT fact.id AS fact_id, causes.id AS cause_id FROM $affectedFactTypes[i] as fact
        // INNER JOIN new_suspended_causes AS suspension_causes
        // ON suspension_causes.key... = $key_selector(fact)
        // INNER JOIN fact_status
        // ON fact.id = fact_status.fact_id
        // WHERE fact_status.status in ('current', 'suspended')
        // LEFT JOIN fact_suspensions
        // ON fact_suspensions.id = fact_id AND fact_suspendsions.cause_id = cause_id
        // WHERE fact_suspensions.id = NULL
        //
        //
        // WHILE (true):
        //
        // IF NOT EXIST new_suspended RETURN;
        //
        // INSERT INTO fact_suspension(fact_id, cause_id)
        // SELECT fact_id, cause_id FROM new_suspended
        // 
        // 
        // 
        return Task.CompletedTask;
    }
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

public sealed class Helper(
    FactDb _factDb,
    DocumentDb _documents,
    DocumentImporter _importer,
    IFactLoader _factLoader,
    FactAdder _factAdder,
    IFactSuspender _factSuspender)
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

        // Maybe have an update batch builder that's going to just store the new document data as well.
        // Then apply the whole batch to the fact db.
        // Can store the supersession data as well in this case.
        var suspendedDocuments = new List<DocumentId>();
        var restoredDocuments = new List<DocumentId>();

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
                    suspendedDocuments.Add(document.Id);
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
                        restoredDocuments.Add(document.Id);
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
                _factAdder.Add(_factDb, newDocumentsCreation, newFact);
            }
        }

        await _factSuspender.SuspendKeys(
            context,
            _factDb,
            // TODO: store as id into another table.
            new SuspensionCauseTag("document missing from file system"),
            suspendedDocuments);

        var invalidatedIds = await Functionality.InvalidateFacts(context, _factLoader, _factDb);
    }
}
