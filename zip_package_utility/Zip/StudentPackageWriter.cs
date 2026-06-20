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

public readonly record struct PackageWriteResult(
    PackageId PackageId,
    OptionalDocumentId PackageDocumentId,
    string? SkipReason);

public sealed class PackageWriter(
    IDocumentDb db,
    RelatedDocuments relatedDocuments,
    RelatedPaths relatedPaths,
    PackageThesisLookup packageThesisLookup)
{
    private const float PdfImagePageScale = 4.27f;

    public async Task<IReadOnlyList<PackageWriteResult>> WritePackages(
        ThesisWorkbookDomain workbook,
        PackageCollection packages,
        BasePathId outputBasePathId,
        CancellationToken cancellationToken)
    {
        var results = new List<PackageWriteResult>();
        var outputBasePath = db.Get(outputBasePathId).BasePath;
        if (!outputBasePath.HasValue)
        {
            throw new InvalidOperationException("Package output base path must have a filesystem path.");
        }

        foreach (var packageId in packages.Ids)
        {
            var package = packages[packageId];
            var thesis = workbook.Theses[package.ThesisId];
            var student = workbook.Students[thesis.StudentId];
            var teacher = workbook.Teachers[thesis.TeacherId];
            var skipReason = GetPackageSkipReason(package);
            if (skipReason is not null)
            {
                results.Add(new(
                    PackageId: packageId,
                    PackageDocumentId: OptionalDocumentId.Null,
                    SkipReason: skipReason));
                continue;
            }

            var teacherDir = Path.Combine(
                outputBasePath.Value,
                PathSegmentSanitizer.Sanitize(teacher.DisplayName));
            Directory.CreateDirectory(teacherDir);
            var zipPath = Path.Combine(
                teacherDir,
                $"{PathSegmentSanitizer.Sanitize(student.DisplayName)}.zip");

            var zipDoc = db.EnsureDocument(new()
            {
                BasePath = outputBasePathId,
                DocumentFormat = DocumentFormat1.Zip,
                FilePath = FilePath.CreateRelativeToBasePath(
                    basePath: outputBasePath,
                    fullFilePath: zipPath),
            });
            packageThesisLookup.Set(zipDoc.Id, package.ThesisId);
            RegisterPackageRelations(
                packageId: zipDoc.Id,
                package: package,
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
                        pages: package.GetPages(ScannedThesisDocumentType.Aviz).Take(1),
                        output: e,
                        cancellationToken: cancellationToken);
                }

                await using (var e = await OpenEntry(
                                 archive,
                                 "formular.pdf",
                                 cancellationToken))
                {
                    await WriteImagesPdf(
                        pages: package.GetPages(ScannedThesisDocumentType.Formular).Take(1),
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
                        package: package,
                        output: e,
                        cancellationToken: cancellationToken);
                }
            }

            results.Add(new(
                PackageId: packageId,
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
        ThesisPackage package,
        BasePathId outputBasePathId)
    {
        var originalThesisPdfId = package.OriginalThesisPdfId.Id;
        relatedDocuments.Add(packageId, originalThesisPdfId);
        relatedPaths.Add(
            a: db.Get(originalThesisPdfId).BasePathId,
            b: outputBasePathId);

        foreach (var imageId in package.GetAllPackageImageIds())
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

    private static string? GetPackageSkipReason(ThesisPackage package)
    {
        if (!package.OriginalThesisPdfId.HasValue)
        {
            return "no matched original thesis PDF";
        }

        var missing = new List<string>();
        if (package.OriginalTitlePages[WrittenThesisLanguage.Ro] is null)
        {
            missing.Add("Romanian title page in original thesis PDF");
        }
        if (package.Buckets[ScannedThesisDocumentType.TitlePageRo].Count == 0)
        {
            missing.Add("Romanian title page");
        }
        if (package.Buckets[ScannedThesisDocumentType.Declaration].Count == 0)
        {
            missing.Add("declaration");
        }
        if (package.Buckets[ScannedThesisDocumentType.Aviz].Count == 0)
        {
            missing.Add("aviz");
        }
        if (package.Buckets[ScannedThesisDocumentType.Formular].Count == 0)
        {
            missing.Add("formular");
        }

        return missing.Count == 0
            ? null
            : $"missing {string.Join(", ", missing)}";
    }

    private async Task WriteThesisPdf(
        LocalStudent student,
        ThesisPackage package,
        Stream output,
        CancellationToken cancellationToken)
    {
        var originalThesisPdf = db.Get(package.OriginalThesisPdfId.Id);
        using var originalDocument = PdfDocument.Open(originalThesisPdf.FullPath);
        using var builder = new PdfDocumentBuilder();

        AddPngPage(
            builder: builder,
            pageInfo: package.GetPages(ScannedThesisDocumentType.TitlePageRo)[0]);

        var russianTitlePages = package.GetPages(ScannedThesisDocumentType.TitlePageRu);
        if (russianTitlePages.Count > 0)
        {
            AddPngPage(
                builder: builder,
                pageInfo: russianTitlePages[0]);
        }

        var skipTitlePages = package.HasRussianOriginalTitlePage(student) ? 2 : 1;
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

        var declarationPages = package.GetPages(ScannedThesisDocumentType.Declaration);
        AddPngPage(
            builder: builder,
            pageInfo: declarationPages[0]);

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
                pageInfo: page);
        }

        await output.WriteAsync(builder.Build(), cancellationToken);
    }

    private void AddPngPage(
        PdfDocumentBuilder builder,
        ClassifiedPageInfo pageInfo)
    {
        using var stream = OpenReadablePngStream(
            pageInfo: pageInfo,
            dimensions: out var dims);
        PdfPageBuilder page;
        page = builder.AddPage(
            width: dims.Width / PdfImagePageScale,
            height: dims.Height / PdfImagePageScale);

        page.AddPng(
            stream,
            new PdfRectangle(
                x1: 0,
                y1: 0,
                x2: dims.Width / PdfImagePageScale,
                y2: dims.Height / PdfImagePageScale));
    }

    private Stream OpenReadablePngStream(
        ClassifiedPageInfo pageInfo,
        out (float Width, float Height) dimensions)
    {
        var degrees = pageInfo.Classification.Orientation.Degrees;
        var normalizedDegrees = degrees % 360;
        if (normalizedDegrees < 0)
        {
            normalizedDegrees += 360;
        }

        var imageStream = db.Get(pageInfo.ImageId).OpenReadStream();
        if (normalizedDegrees == 0)
        {
            using var skStream = new SKManagedStream(imageStream, disposeManagedStream: false);
            using var codec = SKCodec.Create(skStream);
            dimensions = (codec.Info.Width, codec.Info.Height);
            imageStream.Seek(0, SeekOrigin.Begin);
            return imageStream;
        }

        using (imageStream)
        using (var sourceBitmap = SKBitmap.Decode(imageStream))
        {
            var rotatedDimensions = normalizedDegrees is 90 or 270
                ? new SKImageInfo(sourceBitmap.Height, sourceBitmap.Width, sourceBitmap.ColorType, sourceBitmap.AlphaType)
                : new SKImageInfo(sourceBitmap.Width, sourceBitmap.Height, sourceBitmap.ColorType, sourceBitmap.AlphaType);
            using var surface = SKSurface.Create(rotatedDimensions);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            ApplyRotation(
                canvas: canvas,
                sourceBitmap: sourceBitmap,
                degrees: normalizedDegrees);
            canvas.DrawBitmap(sourceBitmap, 0, 0);
            canvas.Flush();

            using var image = surface.Snapshot();
            using var encoded = image.Encode(SKEncodedImageFormat.Png, quality: 100);
            var rotatedPngStream = new MemoryStream();
            encoded.SaveTo(rotatedPngStream);
            rotatedPngStream.Position = 0;
            dimensions = (rotatedDimensions.Width, rotatedDimensions.Height);
            return rotatedPngStream;
        }
    }

    private static void ApplyRotation(
        SKCanvas canvas,
        SKBitmap sourceBitmap,
        int degrees)
    {
        switch (degrees)
        {
            case 90:
            {
                canvas.Translate(sourceBitmap.Height, 0);
                canvas.RotateDegrees(90);
                break;
            }
            case 180:
            {
                canvas.Translate(sourceBitmap.Width, sourceBitmap.Height);
                canvas.RotateDegrees(180);
                break;
            }
            case 270:
            {
                canvas.Translate(0, sourceBitmap.Width);
                canvas.RotateDegrees(270);
                break;
            }
            default:
            {
                throw new InvalidOperationException($"Unsupported page rotation: {degrees}.");
            }
        }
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
