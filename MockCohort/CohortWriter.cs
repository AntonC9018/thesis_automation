using MockCohort.Lists;
using MockCohort.Pages;
using MockCohort.Plan;
using MockCohort.Rendering;

namespace MockCohort;

/// <summary>Writes the files of a cohort, laid out as in the README.</summary>
public sealed class CohortWriter : IDisposable
{
    public const string ManifestFileName = "cohort.json";
    public const string WorkbookFileName = "theses.xlsx";
    public const string WebsiteExportDirectoryName = "theses-json";
    public const string ThesisPdfDirectoryName = "theses";
    public const string ScanDirectoryName = "scans";

    private const int BodyPageCount = 2;

    private readonly Cohort _cohort;
    private readonly string _outputDirectory;
    private readonly FontSet _fonts = new();
    private readonly FormPages _forms;
    private readonly PdfRenderer _renderer;

    private CohortWriter(Cohort cohort, string outputDirectory)
    {
        _cohort = cohort;
        _outputDirectory = outputDirectory;
        _forms = new(_fonts, cohort.Year);
        _renderer = new(_fonts);
    }

    public void Dispose()
    {
        _fonts.Dispose();
    }

    public static void Write(Cohort cohort, string outputDirectory)
    {
        if (Directory.Exists(outputDirectory) && Directory.EnumerateFileSystemEntries(outputDirectory).Any())
        {
            throw new OutputDirectoryNotEmptyException(outputDirectory);
        }
        using var writer = new CohortWriter(cohort, outputDirectory);
        writer.Write();
    }

    private void Write()
    {
        WriteLists();
        Parallel.ForEach(_cohort.ThesisPdfs, WriteThesisPdf);
        Parallel.ForEach(_cohort.Scans, WriteScan);

        // Last, so that a manifest means that the cohort is complete.
        using var manifest = CreateFile(ManifestFileName);
        manifest.Write(Manifest.Create(_cohort).ToJson());
    }

    private void WriteLists()
    {
        using (var file = CreateFile($"{_cohort.Year}", WorkbookFileName))
        {
            ThesisWorkbook.Write(file, WorkbookLayout.SplitNames, _cohort.Theses);
        }
        using (var file = CreateFile($"{_cohort.LastYear}", WorkbookFileName))
        {
            ThesisWorkbook.Write(file, WorkbookLayout.FullNames, _cohort.LastYearTheses);
        }
        foreach (var supervisorFile in WebsiteExport.Create(_cohort.Theses))
        {
            using var file = CreateFile(
                $"{_cohort.Year}",
                WebsiteExportDirectoryName,
                supervisorFile.FileName);
            file.Write(supervisorFile.Content);
        }
    }

    private void WriteThesisPdf(ThesisPdf pdf)
    {
        var random = DeterministicRandom.Create(_cohort.Seed, pdf.FileName);
        List<string> pages =
        [
            _forms.DrawTitlePage(pdf.Thesis, PageLanguage.Ro, random),
            _forms.DrawTitlePage(pdf.Thesis, PageLanguage.Ru, random),
        ];
        for (int i = 0; i < BodyPageCount; i++)
        {
            pages.Add(_forms.DrawBodyPage(i + 1));
        }

        using var file = CreateFile($"{_cohort.Year}", ThesisPdfDirectoryName, pdf.FileName);
        _renderer.WriteTextPdf(file, pages);
    }

    private void WriteScan(Scan scan)
    {
        var pages = scan.Pages.Select((page, i) =>
        {
            // A sheet that was scanned twice has the same signature but different noise.
            var sheetIndex = page.DuplicateOfIndex ?? i;
            var svg = _forms.Draw(page, CreateRandom("sheet", sheetIndex));
            return new PdfRenderer.PageToScan(svg, page.Condition, CreateRandom("scan", i));
        });

        using var file = CreateFile($"{_cohort.Year}", ScanDirectoryName, scan.FileName);
        _renderer.WriteScanPdf(file, pages);
        return;

        DeterministicRandom CreateRandom(string purpose, int pageIndex)
        {
            return DeterministicRandom.Create(_cohort.Seed, $"{scan.FileName} {purpose} {pageIndex}");
        }
    }

    private FileStream CreateFile(params ReadOnlySpan<string> relativePath)
    {
        var path = Path.Combine([_outputDirectory, .. relativePath]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new(path, FileMode.CreateNew, FileAccess.ReadWrite);
    }
}

public sealed class OutputDirectoryNotEmptyException(string path)
    : Exception($"The output directory '{path}' already has files. Delete it or choose another one.");
