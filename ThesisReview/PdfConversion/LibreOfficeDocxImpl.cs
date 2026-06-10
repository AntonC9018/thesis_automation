using System.Diagnostics;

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

    public static async ValueTask<IDocxPdfConverter?> TryCreate(
        CancellationToken cancellationToken)
    {
        foreach (var candidate in CandidateExecutables)
        {
            if (await VerifyExecutable(candidate, cancellationToken))
            {
                var ret = new LibreOfficeDocxPdfConverter(candidate);
                return ret;
            }
        }

        return null;
    }

    public async ValueTask ToPdf(
        DocxPdfConversionBatch batch,
        IDocxConversionErrorSink errors,
        CancellationToken cancellationToken)
    {
        if (batch.Requests.Count == 0)
        {
            return;
        }

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "docx_conversion",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var copiedInputs = new List<CopiedInput>(capacity: batch.Requests.Count);
            for (int i = 0; i < batch.Requests.Count; i++)
            {
                var request = batch.Requests[i];
                var copiedPath = Path.Combine(
                    tempDirectory,
                    $"input_{i:0000}.docx");
                File.Copy(
                    sourceFileName: request.SourceDocxPath,
                    destFileName: copiedPath,
                    overwrite: true);
                copiedInputs.Add(new(
                    Request: request,
                    CopiedDocxPath: copiedPath,
                    ExpectedPdfPath: Path.ChangeExtension(copiedPath, ".pdf")));
            }

            var result = await RunBatchCommand(
                tempDirectory: tempDirectory,
                copiedInputs: copiedInputs,
                cancellationToken: cancellationToken);

            foreach (var input in copiedInputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(input.ExpectedPdfPath))
                {
                    var message = result.ExitCode == 0
                        ? $"LibreOffice did not produce a PDF for '{input.Request.SourceDocxPath}'."
                        : $"""
                          LibreOffice failed to convert '{input.Request.SourceDocxPath}' to PDF.
                          Exit code: {result.ExitCode}
                          stdout:
                          {result.Stdout}
                          stderr:
                          {result.Stderr}
                          """;
                    errors.Add(new PdfOutputMissingError(
                        Base: new BaseDocumentError(
                            DocumentId: input.Request.DocumentId,
                            OutputBasePath: input.Request.OutputBasePath,
                            Message: message,
                            Exception: null)));
                    continue;
                }

                try
                {
                    if (input.Request.PdfOutput.Stream.CanSeek)
                    {
                        input.Request.PdfOutput.Stream.SetLength(0);
                        input.Request.PdfOutput.Stream.Position = 0;
                    }

                    await using var pdfFile = new FileStream(
                        path: input.ExpectedPdfPath,
                        mode: FileMode.Open,
                        access: FileAccess.Read,
                        share: FileShare.Read,
                        bufferSize: 64 * 1024,
                        useAsync: true);
                    await pdfFile.CopyToAsync(
                        destination: input.Request.PdfOutput.Stream,
                        cancellationToken: cancellationToken);
                    if (input.Request.PdfOutput.Stream.CanSeek)
                    {
                        input.Request.PdfOutput.Stream.Position = 0;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add(new PdfConversionError(
                        Base: new BaseDocumentError(
                            DocumentId: input.Request.DocumentId,
                            OutputBasePath: input.Request.OutputBasePath,
                            Message: $"Failed to copy LibreOffice PDF output for '{input.Request.SourceDocxPath}'.",
                            Exception: ex)));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            foreach (var request in batch.Requests)
            {
                errors.Add(new PdfConversionError(
                    Base: new BaseDocumentError(
                        DocumentId: request.DocumentId,
                        OutputBasePath: request.OutputBasePath,
                        Message: $"LibreOffice failed before converting '{request.SourceDocxPath}' to PDF.",
                        Exception: ex)));
            }
        }
        finally
        {
            Directory.Delete(
                path: tempDirectory,
                recursive: true);
        }
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    private async ValueTask<BatchCommandResult> RunBatchCommand(
        string tempDirectory,
        IReadOnlyList<CopiedInput> copiedInputs,
        CancellationToken cancellationToken)
    {
        var process = new Process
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
        foreach (var input in copiedInputs)
        {
            argumentList.Add(input.CopiedDocxPath);
        }

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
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
            var process = new Process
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
            await process.WaitForExitAsync(cancellationToken);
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

    private sealed record CopiedInput(
        DocxPdfConversionRequest Request,
        string CopiedDocxPath,
        string ExpectedPdfPath);

    private readonly record struct BatchCommandResult(
        int ExitCode,
        string Stdout,
        string Stderr);
}
