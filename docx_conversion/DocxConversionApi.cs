using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Common;
using ScheduleLib.Helper;

namespace DocxConversion;

public interface IDocxTemplate<TModel>
{
    public ValueTask FillIn(TModel model, Stream output);
}

public static class DocxTemplateApi
{
    public static void ToRawXmlForInterpolation(
        this IRichTextNode rt,
        StringBuilder sb,
        DocxConverterOptions opts)
    {
        sb.Append("||");
        rt.ToDocxRunsXml(sb, opts);
        sb.Append("||");
    }

    public static async Task ProcessTemplate(
        string outputFile,
        string templatePath,
        object model,
        CancellationToken cancellationToken,
        bool openInExplorer = true)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "node",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        {
            var args = process.StartInfo.ArgumentList;
            args.Add("docx_conversion/index.js");
            args.Add("-i");
            args.Add(templatePath);
            args.Add("-o");
            args.Add(outputFile);
        }

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await using (var writer = new StreamWriter(
                    process.StandardInput.BaseStream,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            await JsonSerializer.SerializeAsync(
                    utf8Json: writer.BaseStream,
                    value: model,
                    cancellationToken: cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }

        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"""
                    Document creation failed with exit code {process.ExitCode}.
                    stdout:
                    {stdout}
                    stderr:
                    {stderr}
                    """);
        }

        if (openInExplorer)
        {
            ExplorerHelper.TryOpenExplorerAndSelectFile(outputFile);
        }
    }
}
