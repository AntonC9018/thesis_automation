using System.Diagnostics;
using DocumentDatabase;

namespace WordPdfConversion;

public sealed class LibreOfficeDocxPdfConverter : IDocxPdfConverter
{
    private static readonly string[] CandidateExecutables =
    [
        "soffice",
        "libreoffice",
        "/Applications/LibreOffice.app/Contents/MacOS/soffice",
    ];

    private readonly string _executablePath;

    private LibreOfficeDocxPdfConverter(string executablePath)
    {
        _executablePath = executablePath;
    }

    public static LibreOfficeDocxPdfConverterFactory Factory => new();

    public static ValueTask<IDocxPdfConverter?> TryCreate(
        ConditionalFactoryErrorSink sink,
        CancellationToken cancellationToken)
    {
        return Factory.Create(
            sink: sink,
            cancellationToken: cancellationToken);
    }

    public readonly struct LibreOfficeDocxPdfConverterFactory
        : IConditionalFactory<IDocxPdfConverter>
    {
        public bool CanCreate => true;

        public async ValueTask<IDocxPdfConverter?> Create(
            ConditionalFactoryErrorSink sink,
            CancellationToken cancellationToken)
        {
            foreach (var candidate in CandidateExecutables)
            {
                if (await VerifyExecutable(
                    executablePath: candidate,
                    cancellationToken: cancellationToken))
                {
                    return new LibreOfficeDocxPdfConverter(
                        executablePath: candidate);
                }
            }

            return null;
        }
    }

    public async ValueTask ToPdf(
        DocumentConversionBatch batch,
        DocxPdfConversionErrorSink errorSink,
        CancellationToken cancellationToken)
    {
        Debug.Assert(!batch.Documents.IsEmpty);

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "docx_conversion",
            Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(tempDirectory);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ReportOutputErrorForBatch(
                batch,
                errorSink: errorSink,
                exception: e);
            return;
        }

        try
        {
            var preparedInputs = PrepareInputs(
                batch,
                tempDirectory: tempDirectory,
                errorSink: errorSink,
                cancellationToken: cancellationToken);
            if (preparedInputs.Count == 0)
            {
                return;
            }

            BatchCommandResult result;
            try
            {
                result = await RunBatchCommand(
                    tempDirectory: tempDirectory,
                    preparedInputs: preparedInputs,
                    cancellationToken: cancellationToken);
            }
            catch (Exception e)
                when (e is not OperationCanceledException)
            {
                ReportOutputErrorForPreparedInputs(
                    preparedInputs: preparedInputs,
                    errorSink: errorSink,
                    exception: e);
                return;
            }

            var reportedOutputPaths = CreateReportedOutputPathSet(result);
            foreach (var i in preparedInputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await i.OutputDocument.CloseStreams(cancellationToken);

                if (!File.Exists(i.ExpectedPdfPath))
                {
                    ReportMissingPdfError(
                        input: i,
                        result: result,
                        reportedOutputPaths: reportedOutputPaths,
                        errorSink: errorSink);
                    continue;
                }

                try
                {
                    File.Copy(
                        sourceFileName: i.ExpectedPdfPath,
                        destFileName: i.OutputDocument.FullPath,
                        overwrite: true);
                }
                catch (Exception e)
                    when (e is not OperationCanceledException)
                {
                    errorSink
                        .ForDocument(i.OutputDocument.Id)
                        .OutputError(e);
                }
            }
        }
        finally
        {
            TryDeleteTempDirectory(tempDirectory);
        }
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    private static List<PreparedDocumentConversion> PrepareInputs(
        DocumentConversionBatch batch,
        string tempDirectory,
        DocxPdfConversionErrorSink errorSink,
        CancellationToken cancellationToken)
    {
        var preparedInputs = new List<PreparedDocumentConversion>(capacity: batch.Documents.Length);
        foreach (var data in batch.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var inputDocument = batch.Database.Get(data.InputDocumentId);
            var outputDocument = batch.Database.Get(data.OutputDocumentId);
            var copiedDocxPath = Path.Combine(
                tempDirectory,
                $"input_{preparedInputs.Count:0000}.docx");
            var expectedPdfPath = Path.ChangeExtension(
                path: copiedDocxPath,
                extension: ".pdf")
                ?? throw new InvalidOperationException("Expected copied DOCX path to have a PDF path.");

            try
            {
                File.Copy(
                    sourceFileName: inputDocument.FullPath,
                    destFileName: copiedDocxPath,
                    overwrite: true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                errorSink
                    .ForDocument(inputDocument.Id)
                    .OpenError(e);
                continue;
            }

            preparedInputs.Add(new(
                InputDocument: inputDocument,
                OutputDocument: outputDocument,
                CopiedDocxPath: copiedDocxPath,
                ExpectedPdfPath: expectedPdfPath));
        }

        return preparedInputs;
    }

    private async ValueTask<BatchCommandResult> RunBatchCommand(
        string tempDirectory,
        IReadOnlyList<PreparedDocumentConversion> preparedInputs,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        var argumentList = process.StartInfo.ArgumentList;
        argumentList.Add("--headless");
        argumentList.Add("--convert-to");
        argumentList.Add("pdf:writer_pdf_Export");
        argumentList.Add("--outdir");
        argumentList.Add(tempDirectory);
        foreach (var input in preparedInputs)
        {
            argumentList.Add(input.CopiedDocxPath);
        }

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            TryKillProcess(process);
            throw;
        }

        return new(
            ExitCode: process.ExitCode,
            Stdout: await stdoutTask,
            Stderr: await stderrTask);
    }

    private static async ValueTask<bool> VerifyExecutable(
        string executablePath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                },
            };
            process.StartInfo.ArgumentList.Add("--version");
            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch
            {
                TryKillProcess(process);
                throw;
            }

            _ = await outputTask;
            _ = await errorTask;
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static void ReportOutputErrorForBatch(
        DocumentConversionBatch batch,
        DocxPdfConversionErrorSink errorSink,
        Exception exception)
    {
        foreach (var data in batch.Documents)
        {
            var outputDocument = batch.Database.Get(data.OutputDocumentId);
            errorSink
                .ForDocument(outputDocument.Id)
                .OutputError(exception);
        }
    }

    private static void ReportOutputErrorForPreparedInputs(
        IReadOnlyList<PreparedDocumentConversion> preparedInputs,
        DocxPdfConversionErrorSink errorSink,
        Exception exception)
    {
        foreach (var input in preparedInputs)
        {
            errorSink
                .ForDocument(input.OutputDocument.Id)
                .OutputError(exception);
        }
    }

    private static Exception CreateMissingPdfException(
        PreparedDocumentConversion input,
        BatchCommandResult result)
    {
        var message = result.ExitCode == 0
            ? $"LibreOffice did not produce a PDF for '{input.InputDocument.FullPath}'."
            : $"""
              LibreOffice failed to convert '{input.InputDocument.FullPath}' to '{input.OutputDocument.FullPath}'.
              Exit code: {result.ExitCode}
              stdout:
              {result.Stdout}
              stderr:
              {result.Stderr}
              """;
        return new InvalidOperationException(message);
    }

    private static void ReportMissingPdfError(
        PreparedDocumentConversion input,
        BatchCommandResult result,
        IReadOnlySet<string> reportedOutputPaths,
        DocxPdfConversionErrorSink errorSink)
    {
        var exception = CreateMissingPdfException(
            input: input,
            result: result);
        if (reportedOutputPaths.Contains(NormalizePathForComparison(input.ExpectedPdfPath)))
        {
            errorSink
                .ForDocument(input.OutputDocument.Id)
                .OutputError(exception);
            return;
        }

        errorSink
            .ForDocument(input.InputDocument.Id)
            .OpenError(exception);
    }

    private static HashSet<string> CreateReportedOutputPathSet(BatchCommandResult result)
    {
        var ret = new HashSet<string>(PathComparer);
        AddStdoutOutputPaths(
            paths: ret,
            stdout: result.Stdout);
        AddFileUriPaths(
            paths: ret,
            text: result.Stderr);
        return ret;
    }

    private static void AddStdoutOutputPaths(HashSet<string> paths, string stdout)
    {
        const string Arrow = " -> ";
        const string UsingFilter = " using filter";

        foreach (var rawLine in stdout.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var arrowIndex = line.IndexOf(
                value: Arrow,
                comparisonType: StringComparison.Ordinal);
            if (arrowIndex < 0)
            {
                continue;
            }

            var outputStart = arrowIndex + Arrow.Length;
            var outputEnd = line.IndexOf(
                value: UsingFilter,
                startIndex: outputStart,
                comparisonType: StringComparison.Ordinal);
            if (outputEnd < 0)
            {
                continue;
            }

            AddPath(
                paths: paths,
                path: line[outputStart..outputEnd]);
        }
    }

    private static void AddFileUriPaths(HashSet<string> paths, string text)
    {
        const string FileUriPrefix = "file://";

        var searchStart = 0;
        while (searchStart < text.Length)
        {
            var start = text.IndexOf(
                value: FileUriPrefix,
                startIndex: searchStart,
                comparisonType: StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                return;
            }

            var end = start;
            while (end < text.Length && !IsFileUriTerminator(text[end]))
            {
                end++;
            }

            var uriText = text[start..end];
            if (Uri.TryCreate(
                uriString: uriText,
                uriKind: UriKind.Absolute,
                result: out var uri) && uri.IsFile)
            {
                AddPath(
                    paths: paths,
                    path: uri.LocalPath);
            }

            searchStart = end + 1;
        }
    }

    private static bool IsFileUriTerminator(char c)
    {
        return char.IsWhiteSpace(c) || c is '<' or '>' or '(' or ')';
    }

    private static void AddPath(HashSet<string> paths, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        paths.Add(NormalizePathForComparison(path));
    }

    private static string NormalizePathForComparison(string path)
    {
        return Path.GetFullPath(path);
    }

    private static StringComparer PathComparer
    {
        get
        {
            return OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
        }
    }

    private static void TryDeleteTempDirectory(string tempDirectory)
    {
        try
        {
            Directory.Delete(
                path: tempDirectory,
                recursive: true);
        }
        catch
        {
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    private readonly record struct PreparedDocumentConversion(
        DocumentAccessor InputDocument,
        DocumentAccessor OutputDocument,
        string CopiedDocxPath,
        string ExpectedPdfPath);

    private readonly record struct BatchCommandResult(
        int ExitCode,
        string Stdout,
        string Stderr);
}
