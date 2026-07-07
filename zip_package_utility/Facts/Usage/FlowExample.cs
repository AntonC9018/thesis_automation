using DocumentDatabase;
using ScheduleLib.Helper;
using ThesisReview;

namespace FactDatabase.Usage;

public interface IRunIdProvider
{
    RunId RunId { get; }
}

public interface IFactAdder
{
    public void Add<T>(FactDb factDb, Creation creation, T factData)
}

public readonly record struct 

public sealed class FactAdder(
    IRunIdProvider _runIdProvider) 
    : IFactAdder
{
    private readonly RunId _runId = _runIdProvider.RunId;

    public void Add<T>(FactDb factDb, Creation creation, T factData)
    {
        factDb.Add<T>(new(
            common: new()
            {
                CreatedAt = DateTimeOffset.UtcNow,
                Creation = creation,
                RunId = _runIdProvider.RunId,
                // N/A
                InputDependenciesHash = new Hash(),
                // Should this hash the ids?
                FullContentHash = Hash.GetFullFactHash(factData),
            },
            factData));
    }
}

public sealed class Helper(
    FactDb _factDb,
    DocumentDb _documents,
    DocumentImporter _importer,
    IFactLoader _factLoader,
    FactAdder _factAdder)
{
    public async Task LoadDocuments(
        TaskExecutionContext context)
    {
        // using var transaction = context.BeginTransaction();
        var docs = await _importer.ImportAll(context, EnumBitArray<DocumentType>.AllSet);
        foreach (var (documentType, ids) in docs)
        {
            var newDocumentsCreation = new AutomaticCreation(
                RuleName: new("new-documents"),
                RuleVersion: new("1"));
            foreach (var newDocument in ids.New)
            {
                var file = _documents.Get(newDocument);
                var fileInfo = new FileInfo(file.FullPath);
                await using var stream = file.OpenReadStream();
                var hash = new Hash(stream);
                var fact = new InputDocumentFact
                {
                    DocumentId = newDocument,
                    DocumentUpdatedAt = fileInfo.LastWriteTimeUtc,
                    Version = hash,
                };
                _factAdder.Add(_factDb, newDocumentsCreation, fact);
            }
        }
        var invalidatedIds = await Functionality.InvalidateFacts(context, _factLoader, _factDb);
    }
}
