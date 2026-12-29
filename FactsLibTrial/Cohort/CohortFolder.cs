using FactsLibTrial.Matching;
using MockCohort;
using MockCohort.Plan;

namespace FactsLibTrial.Cohort;

/// <summary>A cohort that `MockCohort` generated.</summary>
public sealed class CohortFolder
{
    private readonly string _path;

    public CohortFolder(string path)
    {
        _path = path;
        Manifest = Manifest.FromJson(File.ReadAllBytes(Path.Combine(path, CohortWriter.ManifestFileName)));
    }

    public Manifest Manifest { get; }
    public string Scans => GetPath(CohortWriter.ScanDirectoryName);
    public string Theses => GetPath(CohortWriter.ThesisPdfDirectoryName);

    /// <summary>The students who hand in documents. Year theses need none.</summary>
    public StudentRow[] ReadRows()
    {
        return
        [
            .. Manifest.Theses
                .Where(x => x.Type != ThesisType.An && x.Student is not null)
                .Select(x => new StudentRow(
                    Name: TextForm.Clean(x.Student!),
                    Group: TextForm.Clean(x.Group),
                    Supervisor: TextForm.Clean(x.Supervisor),
                    TitleRo: TextForm.Clean(x.TitleRo),
                    TitleRu: TextForm.Clean(x.TitleRu))),
        ];
    }

    private string GetPath(string directoryName)
    {
        return Path.Combine(_path, $"{Manifest.Year}", directoryName);
    }
}
