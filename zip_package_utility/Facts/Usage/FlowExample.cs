using DocumentDatabase;
using ScheduleLib.Helper;
using ThesisReview;

namespace FactDatabase.Usage;

public sealed class Helper(
    FactDb _factDb,
    DocumentImporter _importer,
    IFactLoader _factLoader)
{
    public async Task LoadDocuments(
        TaskExecutionContext context)
    {
        // using var transaction = context.BeginTransaction();
        var docs = await _importer.ImportAll(context, EnumBitArray<DocumentType>.AllSet);
        foreach (var (documentType, ids) in docs)
        {
            foreach (var newDocument in ids.New)
            {
            }
        }
        var invalidatedIds = await Functionality.InvalidateFacts(context, _factLoader, _factDb);
    }
}
