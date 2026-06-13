using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Common;
using ScheduleLib.Helper;

namespace DocxConversion;

public interface IDocxTemplateErrorSink
{
    public void Add(DataWriteError err);
    public void Add(TemplateGenerationError err);
}

public readonly record struct DataWriteError(Exception Exception);
public readonly record struct TemplateGenerationError(string StdError);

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

    public static async Task<bool> ProcessTemplate<TErrorSink>(
        string outputFile,
        string templatePath,
        object model,
        CancellationToken cancellationToken,
        TErrorSink errorSink)
        where TErrorSink : IDocxTemplateErrorSink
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
        try
        {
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
        }
        catch (Exception e)
        {
            errorSink.Add(new DataWriteError(e));
            return false;
        }

        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
        {
            // TODO: Parse the outputs, see which failed exactly.
            _ = stdout;
            errorSink.Add(new TemplateGenerationError(stderr));
            return false;
        }
        return true;
    }
}

