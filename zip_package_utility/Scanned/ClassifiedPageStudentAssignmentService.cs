using DocumentDatabase;
using ThesisReview.Common;

namespace ThesisReview;

public readonly record struct ClassifiedPageInfo(
    DocumentId ImageId,
    ExtractedThesisDocumentInfo Classification);

public readonly record struct AmbiguousDocumentError(
    string SourceText,
    DocumentId FileId);


// See adjacent files, should work in a similar way.
public sealed class ClassifiedPageStudentAssignmentService(
    RelatedDocuments relatedDocuments,
    DocumentThesisLookup documentThesisLookup)
{
    public readonly record struct Sink(TaskExecutionContext context);

    public void AssignClassifiedPagesToTheses(
        TaskExecutionContext context,
        IReadOnlyList<ClassifiedPageInfo> classifiedPages,
        ThesisDocumentAssignments assignments,
        StudentNameMatcher packageMatcher)
    {
        foreach (var group in classifiedPages.GroupBy(x => relatedDocuments.GroupKey(x.ImageId)))
        {
            var pages = group
                .OrderBy(x => x.ImageId.Value)
                .ToArray();
            var sourcePdf = relatedDocuments.FindScannedSourcePdf(pages[0].ImageId);
            var sourceText = sourcePdf.TryGetValue(out var sourcePdfId)
                ? context.Documents.Get(sourcePdfId).FilePath.Value
                : "<unknown scanned PDF>";
            var pageMatches = pages
                .Select(x => new PageStudentMatch(
                    Page: x,
                    Match: MatchClassifiedPage(x, packageMatcher)))
                .ToArray();
            var matchedStudentIds = pageMatches
                .Where(x => x.Match.HasValue)
                .Select(x => x.Match.StudentId)
                .Distinct()
                .ToArray();

            if (matchedStudentIds.Length == 0)
            {
                context.Errors.Add(new AmbiguousDocumentError());
                // Console.WriteLine(
                //     $"Student match result: scanned PDF {sourceText}: skipped; " +
                //     (reasons.Length == 0 ? "no OCR student name was found" : string.Join("; ", reasons)));
                var reasons = pageMatches
                    .Where(x =>
                    {
                        if (x.Match.HasValue)
                        {
                            return false;
                        }
                        var studentName = x.Page.Classification.StudentName;
                        if (studentName != null)
                        {
                            return false;
                        }
                        return true;
                    })
                    .Select(x => (x.Page.Classification.StudentName, x.Match.Reason))
                    .ToArray();
                continue;
            }

            if (matchedStudentIds.Length == 1)
            {
                var groupMatch = MatchClassifiedGroup(pages, packageMatcher);
                if (!groupMatch.HasValue)
                {
                    summary.UnmatchedOrAmbiguousDocuments++;
                    Console.WriteLine(
                        $"Student match result: scanned PDF {sourceText}: skipped; {groupMatch.Reason}");
                    continue;
                }

                var studentId = groupMatch.StudentId;
                if (!TryGetSingleThesisForStudent(
                        theses: theses,
                        studentId: studentId,
                        thesisId: out var thesisId,
                        reason: out var thesisReason))
                {
                    summary.UnmatchedOrAmbiguousDocuments++;
                    Console.WriteLine(
                        $"Student match result: scanned PDF {sourceText}: skipped; {thesisReason}");
                    continue;
                }

                var student = students[studentId];
                summary.MatchedStudentIndices.Add(studentId);
                Console.WriteLine(
                    $"Student match result: scanned PDF {sourceText}: " +
                    $"matched -> '{student.DisplayName}' score={groupMatch.Score:0.##}");
                AssignPagesInSingleStudentGroup(
                    pages: pages,
                    thesisId: thesisId,
                    assignments: assignments,
                    student: student,
                    studentId: studentId);
                continue;
            }

            Console.WriteLine(
                $"Student match result: scanned PDF {sourceText}: " +
                $"split into {matchedStudentIds.Length} student page groups.");
            AssignPagesInMultiStudentGroup(
                pageMatches: pageMatches,
                students: students,
                theses: theses,
                assignments: assignments,
                summary: summary);
        }
    }

    private static StudentMatchResult MatchClassifiedPage(
        ClassifiedPageInfo page,
        StudentNameMatcher matcher)
    {
        var studentName = page.Classification.StudentName;
        if (string.IsNullOrWhiteSpace(studentName))
        {
            return StudentMatchResult.NoMatch("no OCR student name was found");
        }

        return matcher.Match(
            rawName: studentName,
            scope: NameNormalizer.ContainsCyrillic(studentName)
                ? NameMatchScope.PackageCyrillic
                : NameMatchScope.PackageLatin);
    }

    private void AssignPagesInSingleStudentGroup(
        IReadOnlyList<ClassifiedPageInfo> pages,
        LocalThesisId thesisId,
        ThesisDocumentAssignments assignments,
        LocalStudent student,
        LocalStudentId studentId)
    {
        foreach (var page in pages)
        {
            AssignPageToThesis(
                page: page,
                thesisId: thesisId,
                assignments: assignments,
                student: student,
                studentId: studentId);
        }
    }

    private void AssignPagesInMultiStudentGroup(
        IReadOnlyList<PageStudentMatch> pageMatches,
        LocalStudentCollection students,
        LocalThesisCollection theses,
        ThesisDocumentAssignments assignments)
    {
        LocalStudentId? previousMatchedStudentId = null;
        foreach (var pageMatch in pageMatches)
        {
            var page = pageMatch.Page;
            if (!pageMatch.Match.HasValue)
            {
                if (TryInferStudentFromPreviousMatchedPage(
                        page: page,
                        previousMatchedStudentId: previousMatchedStudentId,
                        studentId: out var inferredStudentId))
                {
                    if (!TryGetSingleThesisForStudent(
                            theses: theses,
                            studentId: inferredStudentId,
                            thesisId: out var inferredThesisId,
                            reason: out var inferredThesisReason))
                    {
                        summary.UnmatchedOrAmbiguousDocuments++;
                        Console.WriteLine(
                            $"Student match result: image {db.Get(page.ImageId).FilePath}: skipped; {inferredThesisReason}");
                        continue;
                    }

                    var inferredStudent = students[inferredStudentId];
                    summary.MatchedStudentIndices.Add(inferredStudentId);
                    Console.WriteLine(
                        $"Student match result: image {db.Get(page.ImageId).FilePath}: " +
                        $"inferred declaration -> '{inferredStudent.DisplayName}' from previous matched page.");
                    AssignPageToThesis(
                        page: page,
                        thesisId: inferredThesisId,
                        assignments: assignments,
                        student: inferredStudent,
                        studentId: inferredStudentId);
                    continue;
                }

                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: image {db.Get(page.ImageId).FilePath}: skipped; {pageMatch.Match.Reason}");
                continue;
            }

            var studentId = pageMatch.Match.StudentId;
            previousMatchedStudentId = studentId;
            if (!TryGetSingleThesisForStudent(
                    theses: theses,
                    studentId: studentId,
                    thesisId: out var thesisId,
                    reason: out var thesisReason))
            {
                summary.UnmatchedOrAmbiguousDocuments++;
                Console.WriteLine(
                    $"Student match result: image {db.Get(page.ImageId).FilePath}: skipped; {thesisReason}");
                continue;
            }

            var student = students[studentId];
            summary.MatchedStudentIndices.Add(studentId);
            AssignPageToThesis(
                page: page,
                thesisId: thesisId,
                assignments: assignments,
                student: student,
                studentId: studentId);
        }
    }

    private static bool TryInferStudentFromPreviousMatchedPage(
        ClassifiedPageInfo page,
        LocalStudentId? previousMatchedStudentId,
        out LocalStudentId studentId)
    {
        if (page.Classification.Type == ThesisDocumentType.Declaration
            && string.IsNullOrWhiteSpace(page.Classification.StudentName)
            && previousMatchedStudentId.HasValue)
        {
            studentId = previousMatchedStudentId.Value;
            return true;
        }

        studentId = default;
        return false;
    }

    private void AssignPageToThesis(
        ClassifiedPageInfo page,
        LocalThesisId thesisId,
        ThesisDocumentAssignments assignments,
        LocalStudent student,
        LocalStudentId studentId)
    {
        _ = studentId;
        if (page.Classification.Type == ThesisDocumentType.None)
        {
            Console.WriteLine(
                $"Student match result: image {db.Get(page.ImageId).FilePath}: " +
                $"student '{student.DisplayName}' assigned, discarded unclassified page.");
            return;
        }

        if (!ScannedThesisDocumentsPackage.TryMapBucket(page.Classification, out _))
        {
            Console.WriteLine(
                $"Student match result: image {db.Get(page.ImageId).FilePath}: " +
                $"student '{student.DisplayName}' assigned, no package bucket for type={page.Classification.Type}.");
            return;
        }

        assignments.AssignScannedPage(
            thesisId: thesisId,
            page: page);
        documentThesisLookup.Set(
            documentId: page.ImageId,
            thesisId: thesisId);
    }

    private static StudentMatchResult MatchClassifiedGroup(
        IReadOnlyList<ClassifiedPageInfo> pages,
        StudentNameMatcher matcher)
    {
        var scoreByStudent = new Dictionary<LocalStudentId, double>();
        var reasons = new List<string>();

        foreach (var page in pages)
        {
            var studentName = page.Classification.StudentName;
            if (string.IsNullOrWhiteSpace(studentName))
            {
                continue;
            }

            var match = matcher.Match(
                rawName: studentName,
                scope: NameNormalizer.ContainsCyrillic(studentName)
                    ? NameMatchScope.PackageCyrillic
                    : NameMatchScope.PackageLatin);
            if (!match.HasValue)
            {
                reasons.Add($"'{studentName}': {match.Reason}");
                continue;
            }

            scoreByStudent.TryGetValue(match.StudentId, out var previousScore);
            scoreByStudent[match.StudentId] = previousScore + match.Score;
        }

        if (scoreByStudent.Count == 0)
        {
            var reason = reasons.Count == 0
                ? "no OCR student name was found"
                : string.Join("; ", reasons);
            return StudentMatchResult.NoMatch(reason);
        }

        var orderedScores = scoreByStudent
            .OrderByDescending(x => x.Value)
            .ToArray();
        var best = orderedScores[0];
        var secondScore = orderedScores.Length > 1 ? orderedScores[1].Value : 0;
        if (best.Value < StudentNameMatcher.MinimumClearScore)
        {
            return StudentMatchResult.NoMatch($"low confidence score={best.Value:0.##}");
        }

        if (secondScore > 0 && best.Value - secondScore < StudentNameMatcher.MinimumScoreGap)
        {
            return StudentMatchResult.NoMatch(
                $"ambiguous group match best={best.Value:0.##}, second={secondScore:0.##}");
        }

        return StudentMatchResult.Match(
            studentId: best.Key,
            score: best.Value);
    }

    private static bool TryGetSingleThesisForStudent(
        LocalThesisCollection theses,
        LocalStudentId studentId,
        out LocalThesisId thesisId,
        out string reason)
    {
        var thesisIds = theses.FindByStudent(studentId);
        if (thesisIds.Count == 1)
        {
            thesisId = thesisIds.GetSingle();
            reason = "";
            return true;
        }

        thesisId = LocalThesisId.Null;
        reason = thesisIds.Count == 0
            ? "matched student has no thesis"
            : $"matched student has {thesisIds.Count} theses";
        return false;
    }

    private readonly record struct PageStudentMatch(
        ClassifiedPageInfo Page,
        StudentMatchResult Match);
}
