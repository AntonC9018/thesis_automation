using Microsoft.Extensions.Options;
using ScheduleLib.Helper;
using Tesseract;

public sealed class ScannedThesisDocumentsRecognizer : IDisposable
{
    private readonly OneForEachEnumMemberArray<DocumentLanguage, TesseractEngine> _languageEngines;
    private readonly TesseractEngine _osdEngine;

    public ScannedThesisDocumentsRecognizer(
        IOptions<ScannedThesisDocumentsRecognizerSettings> opts)
    {
        var settings = opts.Value;
        _languageEngines = new();
        foreach (var e in _languageEngines)
        {
            string language = e.Key switch
            {
                DocumentLanguage.Ru => "rus",
                DocumentLanguage.Ro => "ron",
                _ => throw new NotSupportedException(),
            };
            var engine = new TesseractEngine(settings.TesseractTrainedModelsDataPath, language, settings.EngineMode);
            e.Value = engine;
        }

        _osdEngine = new TesseractEngine(settings.TesseractTrainedModelsDataPath, "osd", settings.EngineMode);
    }

    public void Dispose()
    {
        foreach (var x in _languageEngines)
        {
            x.Value.Dispose();
        }
    }

    public async Task<ExtractedThesisDocumentInfo?> Recognize(string filePath, CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        using var pix = Pix.LoadFromFile(filePath);

        OrientationDegrees orientation;
        {
            using var osdPage = _osdEngine.Process(pix, PageSegMode.OsdOnly);
            osdPage.DetectBestOrientation(out int degrees, out float confidence);
            _ = confidence;
            orientation = new(degrees);
        }

        foreach (var (language, engine) in _languageEngines)
        {
            orientation = new(0);
            using var textPage = engine.Process(pix, PageSegMode.Auto);
            var text = textPage.GetText();
            return new()
            {
                DocumentLanguage = language,
                Type = ThesisDocumentType.Aviz,
                Orientation = orientation,
                StudentName = text,
                ThesisTitle = "",
            };
        }
        return null;
    }
}

public sealed class ScannedThesisDocumentsRecognizerSettings
{
    public required string TesseractTrainedModelsDataPath { get; set; }
    public EngineMode EngineMode { get; set; } = EngineMode.Default;
}

public enum ThesisDocumentType
{
    Aviz,
    Formular,
    TitlePage,
    Declaration,
}

public enum DocumentLanguage
{
    Ru,
    Ro,
}

public readonly record struct OrientationDegrees(int degrees);

public sealed class ExtractedThesisDocumentInfo
{
    public required ThesisDocumentType Type { get; init; }
    public required DocumentLanguage DocumentLanguage { get; init; }
    public string? StudentName { get; init; }
    public string? ThesisTitle { get; init; }
    public OrientationDegrees Orientation { get; init; }
}

