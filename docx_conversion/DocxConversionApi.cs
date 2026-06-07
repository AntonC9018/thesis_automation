using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Common;
using ScheduleLib.Helper;

namespace DocxConversion;

public static class DocxConversionApi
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
                ArgumentList =
                {
                    "docx_conversion/index.js",
                    "-i",
                    templatePath,
                    "-o",
                    outputFile,
                },
                RedirectStandardInput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
            },
        };
        process.Start();

        await using var writer = new StreamWriter(
            process.StandardInput.BaseStream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await JsonSerializer.SerializeAsync(
            writer.BaseStream,
            model,
            cancellationToken: cancellationToken);
        await writer.FlushAsync(cancellationToken);
        writer.Close();
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException("Document creation failed. Check the console for errors.");
        }

        if (openInExplorer)
        {
            ExplorerHelper.TryOpenExplorerAndSelectFile(outputFile);
        }
    }

}