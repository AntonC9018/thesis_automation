using System.IO.Compression;
using System.Text.RegularExpressions;
using DocumentDatabase;
using ScheduleLib;
using SkiaSharp;
using ThesisReview;
using ThesisReview.Common;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

public readonly record struct StudentPackageWriteResult(
    LocalStudentId StudentId,
    OptionalDocumentId PackageDocumentId,
    string? SkipReason);

public sealed class StudentPackageWriter(
    IDocumentDb db,
    RelatedDocuments relatedDocuments,
    RelatedPaths relatedPaths,
    PackageStudentLookup packageStudentLookup)
{
    private const float PdfImagePageScale = 4.27f;

    public async Task<IReadOnlyList<StudentPackageWriteResult>> WritePackages(
        StudentPackageCollection students,
        BasePathId outputBasePathId,
        CancellationToken cancellationToken)
    {
        var results = new List<StudentPackageWriteResult>();
        var outputBasePath = db.Get(outputBasePathId).BasePath;
        if (!outputBasePath.HasValue)
        {
            throw new InvalidOperationException("Package output base path must have a filesystem path.");
        }

        foreach (var studentId in students.Ids)
        {
            var student = students[studentId];
            var skipReason = GetPackageSkipReason(student);
            if (skipReason is not null)
            {
                results.Add(new(
                    StudentId: studentId,
                    PackageDocumentId: OptionalDocumentId.Null,
                    SkipReason: skipReason));
                continue;
            }

            var teacherDir = Path.Combine(
                outputBasePath.Value,
                PathSegmentSanitizer.Sanitize(student.TeacherDisplayName));
            Directory.CreateDirectory(teacherDir);
            var zipPath = Path.Combine(
                teacherDir,
                $"{PathSegmentSanitizer.Sanitize(student.StudentDisplayName)}.zip");

            var zipDoc = db.EnsureDocument(new()
            {
                BasePath = outputBasePathId,
                DocumentFormat = DocumentFormat1.Zip,
                FilePath = FilePath.CreateRelativeToBasePath(
                    basePath: outputBasePath,
                    fullFilePath: zipPath),
            });
            packageStudentLookup.Set(zipDoc.Id, studentId);
            RegisterPackageRelations(
                packageId: zipDoc.Id,
                student: student,
                outputBasePathId: outputBasePathId);

            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            await using (var zipStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                await using (var e = await OpenEntry(
                                 archive,
                                 "aviz.pdf",
                                 cancellationToken))
                {
                    await WriteImagesPdf(
                        pages: student.GetPages(ScannedThesisDocumentType.Aviz).Take(1),
                        output: e,
                        cancellationToken: cancellationToken);
                }

                await using (var e = await OpenEntry(
                                 archive,
                                 "formular.pdf",
                                 cancellationToken))
                {
                    await WriteImagesPdf(
                        pages: student.GetPages(ScannedThesisDocumentType.Formular).Take(1),
                        output: e,
                        cancellationToken: cancellationToken);
                }

                await using (var e = await OpenEntry(
                                 archive,
                                 "teza.pdf",
                                 cancellationToken))
                {
                    await WriteThesisPdf(
                        student: student,
                        output: e,
                        cancellationToken: cancellationToken);
                }
            }

            results.Add(new(
                StudentId: studentId,
                PackageDocumentId: zipDoc.Id,
                SkipReason: null));
        }

        return results;
    }

    private static Task<Stream> OpenEntry(
        ZipArchive archive,
        string name,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(archive.CreateEntry(name).Open());
    }

    private void RegisterPackageRelations(
        DocumentId packageId,
        ScannedThesisDocumentsZipState student,
        BasePathId outputBasePathId)
    {
        var originalThesisPdfId = student.OriginalThesisPdfId.Id;
        relatedDocuments.Add(packageId, originalThesisPdfId);
        relatedPaths.Add(
            a: db.Get(originalThesisPdfId).BasePathId,
            b: outputBasePathId);

        foreach (var imageId in student.GetAllPackageImageIds())
        {
            relatedDocuments.Add(packageId, imageId);
            var imageDoc = db.Get(imageId);
            relatedPaths.Add(
                a: imageDoc.BasePathId,
                b: outputBasePathId);
            if (relatedDocuments.FindScannedSourcePdf(imageId).TryGetValue(out var scannedPdfId))
            {
                relatedPaths.Add(
                    a: db.Get(scannedPdfId).BasePathId,
                    b: outputBasePathId);
            }
        }
    }

    private static string? GetPackageSkipReason(ScannedThesisDocumentsZipState student)
    {
        if (!student.OriginalThesisPdfId.HasValue)
        {
            return "no matched original thesis PDF";
        }

        var missing = new List<string>();
        if (student.OriginalTitlePages[WrittenThesisLanguage.Ro] is null)
        {
            missing.Add("Romanian title page in original thesis PDF");
        }
        if (student.Buckets[ScannedThesisDocumentType.TitlePageRo].Count == 0)
        {
            missing.Add("Romanian title page");
        }
        if (student.Buckets[ScannedThesisDocumentType.Declaration].Count == 0)
        {
            missing.Add("declaration");
        }
        if (student.Buckets[ScannedThesisDocumentType.Aviz].Count == 0)
        {
            missing.Add("aviz");
        }
        if (student.Buckets[ScannedThesisDocumentType.Formular].Count == 0)
        {
            missing.Add("formular");
        }

        return missing.Count == 0
            ? null
            : $"missing {string.Join(", ", missing)}";
    }

    private async Task WriteThesisPdf(
        ScannedThesisDocumentsZipState student,
        Stream output,
        CancellationToken cancellationToken)
    {
        var originalThesisPdf = db.Get(student.OriginalThesisPdfId.Id);
        using var originalDocument = PdfDocument.Open(originalThesisPdf.FullPath);
        using var builder = new PdfDocumentBuilder();

        AddPngPage(
            builder: builder,
            imageId: student.GetPages(ScannedThesisDocumentType.TitlePageRo)[0].ImageId);

        var russianTitlePages = student.GetPages(ScannedThesisDocumentType.TitlePageRu);
        if (russianTitlePages.Count > 0)
        {
            AddPngPage(
                builder: builder,
                imageId: russianTitlePages[0].ImageId);
        }

        var skipTitlePages = student.HasRussianOriginalTitlePage ? 2 : 1;
        var effectiveLastPage = FindEffectiveLastPage(
            document: originalDocument,
            minimumPageNumber: skipTitlePages + 1);
        var replaceOriginalDeclaration =
            effectiveLastPage >= skipTitlePages + 1
            && LooksLikeDeclarationPage(originalDocument.GetPage(effectiveLastPage).Text);
        var lastPageToCopy = replaceOriginalDeclaration
            ? effectiveLastPage - 1
            : effectiveLastPage;

        for (var pageNumber = skipTitlePages + 1; pageNumber <= lastPageToCopy; pageNumber++)
        {
            builder.AddPage(
                document: originalDocument,
                pageNumber: pageNumber);
        }

        var declarationPages = student.GetPages(ScannedThesisDocumentType.Declaration);
        AddPngPage(
            builder: builder,
            imageId: declarationPages[0].ImageId);

        await output.WriteAsync(builder.Build(), cancellationToken);
    }

    private async Task WriteImagesPdf(
        IEnumerable<ClassifiedPageInfo> pages,
        Stream output,
        CancellationToken cancellationToken)
    {
        using var builder = new PdfDocumentBuilder();
        foreach (var page in pages)
        {
            AddPngPage(
                builder: builder,
                imageId: page.ImageId);
        }

        await output.WriteAsync(builder.Build(), cancellationToken);
    }

    private void AddPngPage(
        PdfDocumentBuilder builder,
        DocumentId imageId)
    {
        using var stream = db.Get(imageId).OpenReadStream();
        PdfPageBuilder page;
        (float Width, float Height) dims;
        {
            using var skStream = new SKManagedStream(stream, disposeManagedStream: false);
            using var codec = SKCodec.Create(skStream);
            float width = codec.Info.Width / PdfImagePageScale;
            float height = codec.Info.Height / PdfImagePageScale;
            page = builder.AddPage(
                width: width,
                height: height);
            dims = (width, height);
            stream.Seek(0, SeekOrigin.Begin);
        }

        page.AddPng(
            stream,
            new PdfRectangle(
                x1: 0,
                y1: 0,
                x2: dims.Width,
                y2: dims.Height));
    }

    private static int FindEffectiveLastPage(
        PdfDocument document,
        int minimumPageNumber)
    {
        var pageNumber = document.NumberOfPages;
        while (pageNumber >= minimumPageNumber
               && string.IsNullOrWhiteSpace(document.GetPage(pageNumber).Text))
        {
            pageNumber--;
        }

        return pageNumber;
    }

    private static bool LooksLikeDeclarationPage(string text)
    {
        var normalized = NormalizeDocumentTextForSearch(text);
        return normalized.Contains("DECLARATIE PRIVIND CONTRIBUTIA", StringComparison.Ordinal)
               || normalized.Contains("UTILIZAREA INSTRUMENTELOR DE INTELIGEN", StringComparison.Ordinal)
               || normalized.Contains("SUBSEMNAT", StringComparison.Ordinal)
               && normalized.Contains("DECLAR", StringComparison.Ordinal);
    }

    private static string NormalizeDocumentTextForSearch(string value)
    {
        var withoutDiacritics = DiacriticsHelper.RemoveDiacritics(value);
        return Regex.Replace(withoutDiacritics.ToUpperInvariant(), @"\s+", " ").Trim();
    }
}
