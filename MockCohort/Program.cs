using CommandDotNet;
using MockCohort;
using MockCohort.Plan;

return new AppRunner<MockCohortCommands>().Run(args);

public sealed class MockCohortCommands
{
    [DefaultCommand]
    public int Generate(
        IConsole console,
        [Operand(Description = "An empty or new directory.")]
        string output,
        [Option(Description = "The same seed gives the same files.")]
        int seed = 1,
        [Option(Description = "How many students hand in documents.")]
        int students = 16,
        [Option(Description = "The year of the cohort.")]
        int year = 2026)
    {
        if (students < CohortPlanner.MinStudentCount || students > CohortPlanner.MaxStudentCount)
        {
            console.Error.WriteLine(
                $"The number of students must be from {CohortPlanner.MinStudentCount} " +
                $"to {CohortPlanner.MaxStudentCount}.");
            return 1;
        }

        var cohort = CohortPlanner.Plan(new(
            Seed: seed,
            Year: year,
            StudentCount: students));
        try
        {
            CohortWriter.Write(cohort, output);
        }
        catch (OutputDirectoryNotEmptyException ex)
        {
            console.Error.WriteLine(ex.Message);
            return 1;
        }
        console.Out.WriteLine(
            $"Wrote {cohort.ThesisPdfs.Length} theses and {cohort.Scans.Length} scans to '{output}'.");
        return 0;
    }
}
