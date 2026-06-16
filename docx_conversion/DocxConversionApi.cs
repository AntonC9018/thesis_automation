using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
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
    private const string ImplDirectoryMetadataKey = "DocxConversionImplDirectory";
    private const string ImplDirectoryEnvironmentVariable = "DOCX_CONVERSION_IMPL_DIR";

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
        var scriptPath = GetTemplateGeneratorScriptPath(errorSink);
        if (scriptPath == null)
        {
            return false;
        }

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
            args.Add(scriptPath);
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

    private static string? GetTemplateGeneratorScriptPath<TErrorSink>(TErrorSink errorSink)
        where TErrorSink : IDocxTemplateErrorSink
    {
        var implDirectory = Environment.GetEnvironmentVariable(ImplDirectoryEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(implDirectory))
        {
            implDirectory = typeof(DocxTemplateApi)
                .Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(x => x.Key == ImplDirectoryMetadataKey)
                ?.Value;
        }

        if (string.IsNullOrWhiteSpace(implDirectory))
        {
            errorSink.Add(new TemplateGenerationError(
                $"Could not locate the DOCX template generator. Set {ImplDirectoryEnvironmentVariable} to the docx_conversion/impl directory."));
            return null;
        }

        var scriptPath = Path.Combine(
            implDirectory,
            "index.js");
        if (!File.Exists(scriptPath))
        {
            errorSink.Add(new TemplateGenerationError(
                $"Could not find the DOCX template generator script at '{scriptPath}'. Set {ImplDirectoryEnvironmentVariable} to the docx_conversion/impl directory."));
            return null;
        }

        var packagePath = Path.Combine(
            implDirectory,
            "node_modules",
            "docx-templates",
            "package.json");
        if (!File.Exists(packagePath))
        {
            errorSink.Add(new TemplateGenerationError(
                $"DOCX template generator dependencies are missing under '{implDirectory}'. Run 'npm ci --omit=dev' in that directory."));
            return null;
        }

        return scriptPath;
    }
}
