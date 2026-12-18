using MockCohort.Plan;

namespace MockCohort.Tests;

/// <summary>The files of one cohort, shared by the tests that only read them.</summary>
public sealed class GeneratedCohort : IDisposable
{
    public static readonly CohortOptions Options = new(
        Seed: 1,
        Year: 2026,
        StudentCount: 16);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("mock-cohort-");

    public GeneratedCohort()
    {
        Cohort = CohortPlanner.Plan(Options);
        CohortWriter.Write(Cohort, _directory.FullName);
    }

    public Cohort Cohort { get; }
    public string Path => _directory.FullName;

    public string GetPath(string directoryName, string fileName)
    {
        return System.IO.Path.Combine(Path, $"{Cohort.Year}", directoryName, fileName);
    }

    public void Dispose()
    {
        _directory.Delete(recursive: true);
    }
}
