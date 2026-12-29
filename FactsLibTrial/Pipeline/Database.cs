using FactsLib;
using FactsLibTrial.Matching;

namespace FactsLibTrial.Pipeline;

public readonly record struct DatabasePaths(
    string Work,
    string Scans,
    string Theses)
{
    public string Database => Path.Combine(Work, "theses.db");
    public string Packages => Path.Combine(Work, "packages");
}

/// <summary>The facts of one year, and what the app does with them.</summary>
public sealed class Database : IAsyncDisposable
{
    private readonly DatabasePaths _paths;
    private readonly PipelineRules _rules;
    private readonly FactsEngine _engine;
    private readonly Partition _year;

    private Database(
        DatabasePaths paths,
        PipelineRules rules,
        FactsEngine engine,
        Partition year)
    {
        _paths = paths;
        _rules = rules;
        _engine = engine;
        _year = year;
    }

    public static async Task<Database> Open(
        DatabasePaths paths,
        Year year,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.Work);
        var facts = new FactsBuilder();
        var rules = new PipelineRules(facts);
        var handlers = new OpenHandlers
        {
            // The trial starts again instead of keeping old databases.
            OnMigrationNeeded = (_, _) => throw new InvalidOperationException(
                $"Delete '{paths.Work}', since the declarations changed."),
            OnFilesFolderMissing = (files, _) => throw new InvalidOperationException(
                $"The folder '{files.Folder}' is missing."),
        };
        var engine = await facts.Open(
            new DatabaseOptions
            {
                Path = paths.Database,
            },
            handlers,
            cancellationToken);
        var partition = await engine.OpenPartition(
            rules.Years,
            year,
            new PartitionOptions
            {
                Mode = PartitionMode.OpenOrCreate,
                InputFolders =
                {
                    [rules.Scans] = paths.Scans,
                    [rules.Theses] = paths.Theses,
                },
                OutputFolders =
                {
                    [rules.Packages] = paths.Packages,
                },
            },
            cancellationToken);
        return new(paths, rules, engine, partition);
    }

    /// <summary>Records the list and the files in the folders. Returns students the user should look at.</summary>
    public async Task<Student[]> Import(StudentRow[] rows, CancellationToken cancellationToken)
    {
        var current = await ReadCurrent<Student>(cancellationToken);
        var import = StudentImport.Match(rows, current: [.. current]);
        var scans = new List<Scan>();
        foreach (var name in ListPdfs(_paths.Scans))
        {
            scans.Add(new(name, await _year.InputFile(_rules.Scans, name, cancellationToken)));
        }
        var theses = new List<ThesisPdf>();
        foreach (var name in ListPdfs(_paths.Theses))
        {
            theses.Add(new(name, await _year.InputFile(_rules.Theses, name, cancellationToken)));
        }

        using var changes = _year.NewChangeSet();
        changes.Rescan(import.Students);
        changes.Rescan(scans);
        changes.Rescan(theses);
        await changes.Save(cancellationToken);
        return import.Ambiguous;
    }

    private static IEnumerable<string> ListPdfs(string folder)
    {
        return Directory
            .EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories)
            .Select(x => Path.GetRelativePath(folder, x).Replace('\\', '/'));
    }

    public async Task Run(RunLog log, CancellationToken cancellationToken)
    {
        var jobs = new PipelineJobs(_rules, log);
        await using var run = await _year.StartRun(cancellationToken);
        await run.ExecuteAll(
            new ExecuteAllOptions
            {
                Rules = jobs.CreateCode(),
            },
            cancellationToken);
        await run.Finish(cancellationToken);
    }

    /// <summary>Returns a line for each file in the folder of the ZIPs that changed or needs the user.</summary>
    public async Task<string[]> Publish(CancellationToken cancellationToken)
    {
        using var result = await _year.Publish(_rules.Packages, new PublishOptions(), cancellationToken);
        return
        [
            .. result.Files
                .Where(x => x.Status != PublishStatus.Unchanged)
                .Select(x => x.ToString()!),
        ];
    }

    public async Task<List<TFact>> ReadCurrent<TFact>(CancellationToken cancellationToken)
        where TFact : notnull
    {
        await using var facts = _year.QueryAllCurrent<TFact>(cancellationToken);
        return await facts
            .Select(x => x.GetValue())
            .ToListAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _year.DisposeAsync();
        await _engine.DisposeAsync();
    }
}
