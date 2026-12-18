using System.Collections.Concurrent;
using System.Security.Cryptography;
using MockCohort.Plan;
using UglyToad.PdfPig;

namespace MockCohort.Tests;

public sealed class GeneratedFilesTests(GeneratedCohort _generated) : IClassFixture<GeneratedCohort>
{
    [Fact]
    public void SameSeedGivesSameFiles()
    {
        using var second = new GeneratedCohort();

        Assert.Equal(expected: HashFiles(_generated.Path), actual: HashFiles(second.Path));
    }

    [Fact]
    public void DoesNotWriteOverExistingFiles()
    {
        Assert.Throws<OutputDirectoryNotEmptyException>(
            () => CohortWriter.Write(_generated.Cohort, _generated.Path));
    }

    [Fact]
    public void ThesisPdfsHaveTextTitlePagesInBothLanguages()
    {
        foreach (var pdf in _generated.Cohort.ThesisPdfs)
        {
            using var document = PdfDocument.Open(
                _generated.GetPath(CohortWriter.ThesisPdfDirectoryName, pdf.FileName));

            AssertTitlePage(PageLanguage.Ro, number: 1);
            AssertTitlePage(PageLanguage.Ru, number: 2);

            void AssertTitlePage(PageLanguage language, int number)
            {
                var words = document.GetPage(number).GetWords().Select(x => x.Text);
                var text = OcrText.Normalize(string.Join(' ', words));
                var title = pdf.Thesis.Title.Get(language);
                Assert.Contains(OcrText.Normalize(pdf.Thesis.Student!.GetName(language)), text);
                Assert.Contains(OcrText.Normalize(title), text);
            }
        }
    }

    [Fact]
    public async Task TesseractReadsNamesAndHeadings()
    {
        var pages = _generated.Cohort.Scans.SelectMany(ReadImages);
        var problems = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(pages, async (scanned, cancellationToken) =>
        {
            var page = scanned.Page;
            var rawText = await Tesseract.Read(
                scanned.Image,
                page.Language ?? PageLanguage.Ro,
                cancellationToken);
            var text = OcrText.Normalize(rawText);

            foreach (var heading in GetHeadings(page))
            {
                if (!OcrText.ContainsWithMisreadLetters(text, OcrText.Normalize(heading)))
                {
                    problems.Add($"{scanned.Name} ({page.Kind}): '{heading}' is not in '{text}'");
                }
            }
            if (page.StudentName is { } name && !text.Contains(OcrText.Normalize(name)))
            {
                problems.Add($"{scanned.Name} ({page.Kind}): '{name}' is not in '{text}'");
            }

            if (page.StudentName is null
                && page.Owner is { } owner
                && text.Contains(OcrText.Normalize(owner.Surname)))
            {
                problems.Add($"{scanned.Name} gives away {owner.Name}");
            }
            if (page.Kind == PageKind.Useless && text.Length != 0)
            {
                problems.Add($"{scanned.Name} is not blank: '{text}'");
            }
        });

        Assert.True(problems.IsEmpty, string.Join("\n", problems));
    }

    private readonly record struct ScannedImage(
        string Name,
        ScannedPage Page,
        byte[] Image);

    private IEnumerable<ScannedImage> ReadImages(Scan scan)
    {
        using var document = PdfDocument.Open(
            _generated.GetPath(CohortWriter.ScanDirectoryName, scan.FileName));
        Assert.Equal(expected: scan.Pages.Length, actual: document.NumberOfPages);
        for (int i = 0; i < scan.Pages.Length; i++)
        {
            var page = document.GetPage(i + 1);
            Assert.Empty(page.Text);
            var image = Assert.Single(page.GetImages());
            yield return new(
                Name: $"{scan.FileName} page {i + 1}",
                Page: scan.Pages[i],
                Image: image.RawBytes.ToArray());
        }
    }

    /// <summary>What the old classifier tells the kinds of pages apart by.</summary>
    private static string[] GetHeadings(ScannedPage page)
    {
        return (page.Kind, page.Language) switch
        {
            (PageKind.TitlePage, PageLanguage.Ro) =>
            [
                "UNIVERSITATEA DE STAT",
                "FACULTATEA DE MATEMATICĂ",
                "DEPARTAMENTUL",
            ],
            (PageKind.TitlePage, PageLanguage.Ru) =>
            [
                "МОЛДАВСКИЙ ГОСУДАРСТВЕННЫЙ УНИВЕРСИТЕТ",
                "ФАКУЛЬТЕТ МАТЕМАТИКИ",
                "ДЕПАРТАМЕНТ",
            ],
            (PageKind.Aviz, PageLanguage.Ro) => ["AVIZ", "pe tema", "studentul"],
            (PageKind.Aviz, PageLanguage.Ru) =>
            [
                "Отзыв руководителя",
                "на тему",
                "Разработанной студентом",
            ],
            (PageKind.Formular, PageLanguage.Ro) =>
            [
                "FORMULAR DE EVALUARE A ORIGINALITĂȚII",
                "VERIFICAREA ANTIPLAGIAT",
                "Autorul tezei/proiectului/lucrării",
                "Titlul tezei/proiectului/lucrării",
            ],
            (PageKind.Declaration, PageLanguage.Ro) =>
            [
                "DECLARAȚIE PRIVIND CONTRIBUȚIA",
                "UTILIZAREA INSTRUMENTELOR DE INTELIGENȚĂ",
                "Subsemnatul",
                "declar pe propria",
            ],
            (PageKind.Useless, null) => [],
            _ => throw new ArgumentException($"Unexpected {page.Kind} in {page.Language}.", nameof(page)),
        };
    }

    private static SortedDictionary<string, string> HashFiles(string directory)
    {
        var ret = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var hash = SHA256.HashData(File.ReadAllBytes(file));
            ret.Add(Path.GetRelativePath(directory, file), Convert.ToHexString(hash));
        }
        return ret;
    }
}
