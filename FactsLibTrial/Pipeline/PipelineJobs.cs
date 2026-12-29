using System.Collections.Concurrent;
using System.IO.Compression;
using FactsLib;
using FactsLibTrial.Matching;
using FactsLibTrial.Pages;

namespace FactsLibTrial.Pipeline;

/// <summary>What happened in one run. The engine cannot be asked for it yet (FactsLib #79).</summary>
public sealed class RunLog
{
    private readonly ConcurrentDictionary<string, int> _started = new();
    private readonly ConcurrentQueue<string> _failures = new();

    public IReadOnlyDictionary<string, int> Started => _started;
    public IReadOnlyCollection<string> Failures => _failures;

    public void Start(string rule)
    {
        _started.AddOrUpdate(rule, 1, (_, count) => count + 1);
    }

    public void Fail(string job, string message)
    {
        _failures.Enqueue($"{job}: {message}");
    }
}

public sealed class PipelineJobs(PipelineRules _rules, RunLog _log)
{
    /// <summary>With the real time in them, no two ZIPs would be the same.</summary>
    private static readonly DateTimeOffset ZipTime = new(
        year: 2026,
        month: 1,
        day: 1,
        hour: 0,
        minute: 0,
        second: 0,
        TimeSpan.Zero);

    private static readonly FormKind[] RequiredForms =
    [
        FormKind.TitlePageRo,
        FormKind.Aviz,
        FormKind.Formular,
        FormKind.Declaration,
    ];

    public RuleCode[] CreateCode()
    {
        // A crash costs at most one chunk, so the slowest rule has the smallest one.
        return
        [
            _rules.Split.RunWith((chunk, ct) => RunEach(chunk.Jobs, Split, ct), chunkSize: 8),
            _rules.Ocr.RunWith((chunk, ct) => RunEach(chunk.Jobs, Ocr, ct), chunkSize: 8),
            _rules.Interpret.RunWith((chunk, ct) => RunEach(chunk.Jobs, Interpret, ct), chunkSize: 100),
            _rules.AssignPages.RunWith((chunk, ct) => RunEach(chunk.Jobs, AssignPages, ct), chunkSize: 100),
            _rules.ReadThesis.RunWith((chunk, ct) => RunEach(chunk.Jobs, ReadThesis, ct), chunkSize: 20),
            _rules.AssignThesis.RunWith((chunk, ct) => RunEach(chunk.Jobs, AssignThesis, ct), chunkSize: 100),
            _rules.Pack.RunWith((chunk, ct) => RunEach(chunk.Jobs, Pack, ct), chunkSize: 8),
        ];
    }

    private static Task RunEach<TJob>(
        IEnumerable<TJob> jobs,
        Func<TJob, CancellationToken, Task> run,
        CancellationToken cancellationToken)
    {
        return Parallel.ForEachAsync(jobs, cancellationToken, async (job, ct) => await run(job, ct));
    }

    private async Task Split(Job<SplitInputs, Page[]> job, CancellationToken cancellationToken)
    {
        _log.Start("split");
        var path = job.Inputs.Scan.Path.GetValue();
        var pages = new List<Page>();
        try
        {
            await using var pdf = job.Inputs.Scan.File.OpenRead();
            foreach (var image in PdfFiles.ReadScan(pdf))
            {
                var file = await Write(
                    job.CreateFile($"{image.Number}.jpg"),
                    image.Content,
                    cancellationToken);
                pages.Add(new(new(path, image.Number), file, image.Dpi));
            }
        }
        catch (Exception e) when (e is UnsupportedScanException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
        {
            _log.Fail($"split {path}", e.Message);
            job.Fail(e);
            return;
        }
        job.Complete([.. pages]);
    }

    private async Task Ocr(Job<OcrInputs, PageText> job, CancellationToken cancellationToken)
    {
        _log.Start("ocr");
        var page = job.Inputs.Page;
        var image = await ReadAll(page.Image.GetValue(), cancellationToken);
        var rotation = await Tesseract.FindRotation(image, page.Dpi, cancellationToken);
        var upright = PdfFiles.Rotate(image, clockwiseDegrees: rotation);
        var textRo = await Tesseract.Read(upright, page.Dpi, language: "ron", cancellationToken);
        var textRu = await Tesseract.Read(upright, page.Dpi, language: "rus+eng", cancellationToken);
        var file = await Write(job.CreateFile("upright.jpg"), upright, cancellationToken);
        job.Complete(new(
            Page: page.Key.GetValue(),
            Upright: file,
            TextRo: textRo,
            TextRu: textRu));
    }

    private Task Interpret(Job<InterpretInputs, PageContent> job, CancellationToken cancellationToken)
    {
        _log.Start("interpret");
        var text = job.Inputs.Text;
        var content = PageReader.Read(textRo: text.TextRo.GetValue(), textRu: text.TextRu.GetValue());
        job.Complete(new(
            Page: text.Page.GetValue(),
            Kind: content.Kind,
            Name: content.Name));
        return Task.CompletedTask;
    }

    private Task AssignPages(Job<AssignPagesInputs, PageOwner[]> job, CancellationToken cancellationToken)
    {
        _log.Start("assign pages");
        var russianNames = job.Inputs.ThesisOwners
            .Select(x => x.GetValue())
            .Where(x => x.NameRu is not null)
            .Select(x => new StudentName(x.Student, x.NameRu!));
        var matcher = new StudentMatcher([.. GetNames(job.Inputs.Students), .. russianNames]);
        var pages = job.Inputs.Contents
            .Select(x => x.GetValue())
            .OrderBy(x => x.Page.Number)
            .ToArray();
        job.Complete(PageAssignment.Assign(pages, matcher));
        return Task.CompletedTask;
    }

    private async Task ReadThesis(Job<ReadThesisInputs, ThesisFront> job, CancellationToken cancellationToken)
    {
        _log.Start("read thesis");
        await using var pdf = job.Inputs.Thesis.File.OpenRead();
        var pages = PdfFiles.ReadPageTexts(pdf)
            .Take(2)
            .Select(PageReader.Read)
            .ToArray();
        var isRomanian = pages is [{ Kind: FormKind.TitlePageRo }, ..];
        var hasRussianPage = pages is [_, { Kind: FormKind.TitlePageRu }];
        job.Complete(new(
            Thesis: job.Inputs.Thesis.Path.GetValue(),
            NameRo: isRomanian ? pages[0].Name : null,
            NameRu: hasRussianPage ? pages[1].Name : null,
            TitlePageCount: (isRomanian, hasRussianPage) switch
            {
                (false, _) => 0,
                (true, false) => 1,
                (true, true) => 2,
            }));
    }

    private Task AssignThesis(Job<AssignThesisInputs, ThesisOwner?> job, CancellationToken cancellationToken)
    {
        _log.Start("assign thesis");
        var matcher = new StudentMatcher(GetNames(job.Inputs.Students));
        var front = job.Inputs.Front.GetValue();
        ThesisOwner? owner = null;
        if (front.NameRo is { } name && matcher.Find(name) is { } student)
        {
            owner = new(
                Thesis: front.Thesis,
                Student: student,
                NameRu: front.NameRu);
        }
        job.Complete(owner);
        return Task.CompletedTask;
    }

    private static StudentName[] GetNames(FactCollection<Student> students)
    {
        return
        [
            .. students
                .Select(x => x.GetValue())
                .Select(x => new StudentName(x.Id, x.Name)),
        ];
    }

    private async Task Pack(Job<PackInputs, PackOutputs> job, CancellationToken cancellationToken)
    {
        _log.Start("pack");
        var student = job.Inputs.Student.GetValue();
        // The later one of two scans of a form counts (ADR 0004).
        var pages = job.Inputs.Contents
            .Select(x => x.GetValue())
            .OrderBy(x => x.Page.Pdf, StringComparer.Ordinal)
            .ThenBy(x => x.Page.Number)
            .GroupBy(x => x.Kind)
            .ToDictionary(x => x.Key, x => x.Last().Page);
        var missing = RequiredForms
            .Where(x => !pages.ContainsKey(x))
            .Select(x => $"{x}")
            .ToList();
        if (job.Inputs.Thesis is null)
        {
            missing.Insert(0, "Thesis");
        }
        var completeness = new Completeness(student.Id, Missing: string.Join(", ", missing));
        if (missing.Count != 0)
        {
            job.Complete(new(completeness, Package: null));
            return;
        }

        var files = job.Inputs.Texts.ToDictionary(x => x.Page.GetValue(), x => x.Upright.GetValue());
        var images = new Dictionary<FormKind, byte[]>();
        foreach (var (kind, page) in pages)
        {
            images.Add(kind, await ReadAll(files[page], cancellationToken));
        }
        await using var pdf = job.Inputs.Thesis!.Value.File.OpenRead();
        var thesis = PackThesis(pdf, images, titlePageCount: job.Inputs.Front!.Value.TitlePageCount);

        var name = $"{ToFileName(student.Supervisor)}/{ToFileName(student.Name)}.zip";
        await using var zip = job.CreateFile(name);
        await using (var archive = new ZipArchive(zip.Stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            await Add(archive, "aviz.pdf", PdfFiles.FromImage(images[FormKind.Aviz]), cancellationToken);
            await Add(archive, "formular.pdf", PdfFiles.FromImage(images[FormKind.Formular]), cancellationToken);
            await Add(archive, "teza.pdf", thesis, cancellationToken);
        }
        job.Complete(new(completeness, new Package(student.Id, await zip.Complete(cancellationToken))));
    }

    /// <summary>Replaces the title pages and the declaration of the thesis by the signed ones (ADR 0004).</summary>
    private static byte[] PackThesis(
        Stream pdf,
        Dictionary<FormKind, byte[]> images,
        int titlePageCount)
    {
        var texts = PdfFiles.ReadPageTexts(pdf);
        pdf.Position = 0;
        var pageCount = texts.Length;
        if (pageCount > titlePageCount && PageReader.Read(texts[^1]).Kind == FormKind.Declaration)
        {
            pageCount--;
        }
        var before = new List<byte[]>
        {
            images[FormKind.TitlePageRo],
        };
        if (images.TryGetValue(FormKind.TitlePageRu, out var titlePageRu))
        {
            before.Add(titlePageRu);
        }
        return PdfFiles.Combine(
            before: before,
            source: pdf,
            pages: Enumerable.Range(titlePageCount + 1, count: pageCount - titlePageCount),
            after: [images[FormKind.Declaration]]);
    }

    private static string ToFileName(string name)
    {
        const string notAllowed = "<>:\"/\\|?*";
        var letters = name.Select(x => notAllowed.Contains(x) || char.IsControl(x) ? '_' : x);
        return string.Concat(letters).Trim(' ', '.');
    }

    private static async Task Add(
        ZipArchive archive,
        string name,
        byte[] content,
        CancellationToken cancellationToken)
    {
        // Images do not get smaller.
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = ZipTime;
        await using var stream = await entry.OpenAsync(cancellationToken);
        await stream.WriteAsync(content, cancellationToken);
    }

    private static async Task<byte[]> ReadAll(FactFile file, CancellationToken cancellationToken)
    {
        await using var stream = file.OpenRead();
        using var content = new MemoryStream();
        await stream.CopyToAsync(content, cancellationToken);
        return content.ToArray();
    }

    private static async Task<FactFile> Write(
        FactFileWriter writer,
        byte[] content,
        CancellationToken cancellationToken)
    {
        await using (writer)
        {
            await writer.Stream.WriteAsync(content, cancellationToken);
            return await writer.Complete(cancellationToken);
        }
    }
}
