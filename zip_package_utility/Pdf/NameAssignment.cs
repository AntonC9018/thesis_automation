using DocumentDatabase;
using Microsoft.Extensions.DependencyInjection;
using ScheduleLib.Core.Services;
using ScheduleLib.Helper.Parsing;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;

namespace ThesisReview;

public readonly record struct ThesisAssignment(
    DocumentId Document,
    LocalThesisId Thesis);

public readonly record struct ThesisToDocumentAssigner(
    TaskExecutionContext _context,
    INameRemapper _nameRemapper)
{
    public IEnumerable<ThesisAssignment> Assign(
        TaskExecutionContext context,
        IEnumerable<ClassifiedThesisPdfInfo> theses)
    {
        foreach (var thesis in theses)
        {
            var romanianTitlePage = thesis.TitlePages[WrittenThesisLanguage.Ro];
            if (romanianTitlePage is null)
            {
                // Console.WriteLine(
                //     $"Student match result: thesis PDF {doc.FilePath}: skipped; Romanian title page was not found.");
                continue;
            }

            var author = romanianTitlePage.Author;
            if (author == null)
            {
                // Console.WriteLine(
                //     $"Student match result: thesis PDF {doc.FilePath}: skipped; no Latin author was parsed.");
                continue;
            }

            var name = ParseName(author);
            if (name is null)
            {
                // Console.WriteLine("Name not in correct format");
                continue;
            }

            name = _nameRemapper.RemapName(name);

            var match = workbookMatcher.Match(
                name: name,
                scope: NameMatchScope.WorkbookLatin);

            var doc = context.Documents.Get(thesis.DocumentId);
            if (!match.HasValue)
            {
                // Console.WriteLine(
                //     $"Student match result: thesis PDF {doc.FilePath}: skipped; {match.Reason}");
                continue;
            }

            if (!workbook.Theses.TryGetSingleByStudent(match.StudentId, out var thesisId))
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                var thesisCount = workbook.Theses.FindByStudent(match.StudentId).Count;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; " +
                    $"matched student has {thesisCount} theses.");
                continue;
            }

            var student = workbook.Students[match.StudentId];
            if (assignments.TryGetOriginalThesisPdf(thesisId, out var existing)
                && existing.DocumentId != thesis.DocumentId)
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: thesis PDF {doc.FilePath}: skipped; " +
                    $"thesis for student '{student.DisplayName}' already has thesis PDF {db.Get(existing.DocumentId).FilePath}.");
                continue;
            }

            assignments.AssignOriginalThesisPdf(
                thesisId: thesisId,
                info: thesis);
            documentThesisLookup.Set(
                documentId: thesis.DocumentId,
                thesisId: thesisId);
            student.AddAliasesFromTitlePages(thesis.TitlePages);
            Console.WriteLine(
                $"Student match result: thesis PDF {doc.FilePath}: " +
                $"matched '{FormatMatchedAuthor(author, name)}' -> '{student.DisplayName}' " +
                $"score={match.Score:0.##}");
        }
    }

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

public sealed class ThesisToDocumentAssignerFactory(
    [param: FromKeyedServices(NameMappingKeys.Student)] INameRemapper _nameRemapper)
{
    public ThesisToDocumentAssigner Load(TaskExecutionContext context)
    {
        // possibly processes context.Uni into a useful lookup
        // possibly precompute a structure for matching the names
        return new(context, _nameRemapper);
    }

}
