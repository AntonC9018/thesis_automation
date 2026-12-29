using System.Diagnostics;
using CommandDotNet;
using FactsLibTrial.Cohort;
using FactsLibTrial.Pipeline;

return await new AppRunner<TrialCommands>().UseCancellationHandlers().RunAsync(args);

public sealed class TrialCommands
{
    [Command("run", Description = "Imports, runs what changed, and publishes the ZIPs.")]
    public async Task<int> Run(
        IConsole console,
        CancellationToken cancellationToken,
        [Operand(Description = "A folder that MockCohort generated.")]
        string cohort,
        [Operand(Description = "Where the database and the ZIPs go.")]
        string work)
    {
        var folder = new CohortFolder(cohort);
        var paths = new DatabasePaths(
            Work: work,
            Scans: folder.Scans,
            Theses: folder.Theses);
        var log = new RunLog();
        var time = Stopwatch.StartNew();
        await using var database = await Database.Open(paths, new(folder.Manifest.Year), cancellationToken);
        PrintTime("Open");
        foreach (var student in await database.Import(folder.ReadRows(), cancellationToken))
        {
            console.Out.WriteLine($"{student.Name} may be a student who is already in the list.");
        }
        PrintTime("Import");
        await database.Run(log, cancellationToken);
        PrintTime("Run");
        var files = await database.Publish(cancellationToken);
        PrintTime("Publish");

        foreach (var (rule, count) in log.Started.OrderBy(x => x.Key))
        {
            console.Out.WriteLine($"{rule}: {count} jobs");
        }
        foreach (var failure in log.Failures)
        {
            console.Out.WriteLine($"Failed: {failure}");
        }
        foreach (var file in files)
        {
            console.Out.WriteLine(file);
        }

        var differences = await ExpectedResult.FindDifferences(database, folder.Manifest, cancellationToken);
        foreach (var difference in differences)
        {
            console.Out.WriteLine(difference);
        }
        console.Out.WriteLine($"{differences.Length} differences from the expected result.");
        return differences.Length == 0 ? 0 : 1;

        void PrintTime(string step)
        {
            console.Out.WriteLine($"{step}: {time.Elapsed.TotalSeconds:0.00} s");
            time.Restart();
        }
    }

    [Command("crash", Description = "Runs the same, and kills the process again and again until it gets to the end.")]
    public async Task<int> Crash(
        IConsole console,
        CancellationToken cancellationToken,
        [Operand(Description = "A folder that MockCohort generated.")]
        string cohort,
        [Operand(Description = "Where the database and the ZIPs go.")]
        string work,
        [Option(Description = "The longest time until a kill. It must be enough for one chunk.")]
        int maxSeconds = 15,
        [Option(Description = "The same seed kills after the same times.")]
        int seed = 1)
    {
        var random = new Random(seed);
        for (int killCount = 0;; killCount++)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                ArgumentList =
                {
                    "run",
                    cohort,
                    work,
                },
            };
            using var process = Process.Start(start)!;
            var delay = TimeSpan.FromSeconds(random.NextDouble() * maxSeconds);
            await Task.WhenAny(
                process.WaitForExitAsync(cancellationToken),
                Task.Delay(delay, cancellationToken));
            if (process.HasExited)
            {
                console.Out.WriteLine($"Killed {killCount} times before this run.");
                return process.ExitCode;
            }
            process.Kill();
            await process.WaitForExitAsync(cancellationToken);
            console.Out.WriteLine($"Killed after {delay.TotalSeconds:0.0} s.");
        }
    }
}
