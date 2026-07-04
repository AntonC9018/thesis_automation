using DocumentDatabase;
using DocumentDatabase.Persistence.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using ScheduleLib.Core.Services;
using ScheduleLib.Helper.Parsing;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;

namespace ThesisReview;

public readonly record struct ThesisAssignment(
    DocumentId Document,
    LocalThesisId Thesis);

public readonly record struct ThesisAssignmentResult(
    List<ThesisAssignment> Items);

public readonly record struct ThesisAssignmentErrorSink(
    TaskExecutionContext Context,
    DocumentId ThesisPdfId)
{
    // TODO: Implement error types for this and add them to presenter.
    // Have a tagged union for these.
    public void NoRomanianTitlePage()
    {
    }
    public void NoAuthor()
    {
    }
    public void BadAuthorName()
    {
    }
    public void NotMatched(StudentMatchError matchError)
    {
    }
    public void MoreThanOneThesis(LocalThesisId[] matchedIds)
    {
    }
}

public sealed class Thesis

public sealed class ThesisToDocumentAssigner(
    [param: FromKeyedServices(NameMappingKeys.Student)] INameRemapper _nameRemapper,
    ThesisWorkbookDomain _uni,
    IRunWriter<ThesisAssignmentResult> _runWriter)
{
    public ThesisAssignmentResult Assign(
        TaskExecutionContext context,
        StudentNameMatcher matcher,
        IEnumerable<ThesisPdfInfo> theses)
    {
        var result = new List<ThesisAssignment>();
        foreach (var thesis in theses)
        {
            var errorSink = new ThesisAssignmentErrorSink(context, thesis.DocumentId);

            var romanianTitlePage = thesis.TitlePages[WrittenThesisLanguage.Ro];
            if (romanianTitlePage is null)
            {
                errorSink.NoRomanianTitlePage();
                continue;
            }

            var author = romanianTitlePage.Author;
            if (author == null)
            {
                errorSink.NoAuthor();
                continue;
            }

            var name = ParseName(author);
            if (name is null)
            {
                errorSink.BadAuthorName();
                continue;
            }

            name = _nameRemapper.RemapName(name);

            var match = matcher.Match(
                name: name,
                script: NameScript.Latin);

            if (match.IsError)
            {
                errorSink.NotMatched(match.GetError());
                continue;
            }

            var studentTheses = _uni.Theses.FindByStudent(match.StudentId);
            if (!studentTheses.IsSingle)
            {
                errorSink.MoreThanOneThesis(studentTheses.ToArray());
                continue;
            }

            var x = new ThesisAssignment(
                thesis.DocumentId,
                studentTheses.GetSingle());
            result.Add(x);

            context.Events.Add(Key, (match.BestScore, match.StudentId, x));
        }
        var ret = new ThesisAssignmentResult(result);
        _runWriter.WriteRunResult(context, ret);
        return ret;
    }

    public static readonly ExecutionEventKey<(
        double Score,
        LocalStudentId StudentId,
        ThesisAssignment Assignment)> Key 
        = new("ThesisToDocumentAssignment");

    private static Name? ParseName(string rawName)
    {
        var parser = new Parser(rawName);
        var parsedName = NameHelper.TryParseName(ref parser);
        if (parsedName is null)
        {
            return null;
        }

        parser.SkipWhitespace();
        if (!parser.IsEmpty)
        {
            return null;
        }
        return parsedName;
    }
}
