using DocumentDatabase;
using DocumentDatabase.Persistence.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace ThesisReview;

public sealed class AssignerFactory
{
    public Assigner CreateAssigner(TaskExecutionContext context)
    {
        return ActivatorUtilities.CreateInstance<Assigner>(context.ServiceProvider, context);
    }
}

public readonly record struct ClassifiedImagesBatch(
    IEnumerable<ClassifiedThesisDocumentImage> Values);
public readonly record struct ClassifiedImagesThesisAssignmentResult(
    IEnumerable<ThesisAssignment> Assignments);
public readonly record struct ThesisPdfThesisAssignmentResult(
    IEnumerable<ThesisAssignment> Assignments);


public sealed class Assigner(
    TaskExecutionContext _context,
    IRunWriter<ClassifiedImagesThesisAssignmentResult> _imageRunWriter,
    IRunWriter<ThesisPdfThesisAssignmentResult> _thesisPdfRunWriter,
    ThesisWorkbookDomain uni) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
    }

    public ThesisPdfThesisAssignmentResult Assign(
        DocumentBatch thesisPdfs)
    {
        _imageRunWriter.
    }

    public ClassifiedImagesThesisAssignmentResult Assign(
        ClassifiedImagesBatch classifiedImages)
    {
    }

    private static async Task<ThesisAssignmentResult> ReassignTheses(
        IEnumerable<DocumentId> explicitThesisPdfs,
        TaskExecutionContext context,
        ThesisPdfWithoutAssignmentLoader failedThesisDocumentLoader,
        DirtyDocumentsDb dirtyDocuments,
        ThesisToDocumentAssigner assigner)
    {
        var newOrUpdatedThesisPdfInfos = await GetThesisPdfInfos(context, new(explicitThesisPdfs));

        var matcher = StudentNameMatcher.Create(context, uni.Students);
        var result = assigner.Assign(
            context,
            matcher,
            newOrUpdatedThesisPdfInfos);
        return result;
    }

    public object AssignThesesToThesisPdfs(
        DocumentBatch batch)
    {
        throw new NotImplementedException();
    }

    private static async ValueTask<List<ThesisPdfInfo>> GetThesisPdfInfos(
        TaskExecutionContext context,
        DocumentBatch thesisPdfIds)
    {
        var result = new List<ThesisPdfInfo>();
        foreach (var docId in thesisPdfIds)
        {
            var doc = context.Documents.Get(docId);
            TitlePages titlePages;
            {
                using var fileStream = doc.OpenReadStream();
                titlePages = await ThesisTitlePageReader.ReadTitlePages(fileStream);
            }
            result.Add(new(
                DocumentId: docId,
                TitlePages: titlePages));
        }

        return result;
    }


    public object AssignThesesToClassifiedImages(
        List<ClassifiedThesisDocumentImage> items)
    {
        throw new NotImplementedException();
    }
}
