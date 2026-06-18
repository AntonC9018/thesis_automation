using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using Microsoft.Extensions.Options;
using ScheduleLib.Helper;
using System.Text.RegularExpressions;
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

        _osdEngine.Dispose();
    }

    public Task<ExtractedThesisDocumentInfo?> Recognize(string filePath, CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        using var pix = Pix.LoadFromFile(filePath);

        var orientation = DetectOrientation(pix);
        using var readablePix = RotateToReadableOrientation(pix, orientation);

        RecognizedPageCandidate bestCandidate = default;
        foreach (var (language, engine) in _languageEngines)
        {
            using var textPage = engine.Process(readablePix, PageSegMode.Auto);
            var text = textPage.GetText();
            var candidate = RecognizedPageCandidate.Create(
                language: language,
                text: text,
                confidence: textPage.GetMeanConfidence());

            if (candidate.Score > bestCandidate.Score)
            {
                bestCandidate = candidate;
            }
        }

        if (bestCandidate.DocumentType is ThesisDocumentType.None)
        {
            return Task.FromResult<ExtractedThesisDocumentInfo?>(null);
        }

        return Task.FromResult<ExtractedThesisDocumentInfo?>(new()
        {
            DocumentLanguage = bestCandidate.Language,
            Type = bestCandidate.DocumentType,
            Orientation = orientation,
            StudentName = bestCandidate.StudentName,
            ThesisTitle = bestCandidate.ThesisTitle,
        });
    }

    private OrientationDegrees DetectOrientation(Pix pix)
    {
        try
        {
            using var osdPage = _osdEngine.Process(pix, PageSegMode.OsdOnly);
            osdPage.DetectBestOrientation(out int degrees, out float confidence);
            if (confidence < 1)
            {
                return new(0);
            }

            return new(NormalizeDegrees(degrees));
        }
        catch
        {
            return new(0);
        }
    }

    private static Pix RotateToReadableOrientation(Pix pix, OrientationDegrees orientation)
    {
        return NormalizeDegrees(orientation.Degrees) switch
        {
            90 => pix.Rotate90(-1),
            180 => Rotate180(pix),
            270 => pix.Rotate90(1),
            _ => pix.Clone(),
        };
    }

    private static Pix Rotate180(Pix pix)
    {
        using var intermediate = pix.Rotate90(direction: 1);
        return intermediate.Rotate90(direction: 1);
    }

    private static int NormalizeDegrees(int degrees)
    {
        var normalized = degrees % 360;
        if (normalized < 0)
        {
            normalized += 360;
        }

        return normalized;
    }
}

public sealed class ScannedThesisDocumentsRecognizerSettings
{
    public required string TesseractTrainedModelsDataPath { get; set; }
    public EngineMode EngineMode { get; set; } = EngineMode.Default;
}

public enum ThesisDocumentType
{
    None,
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

public readonly record struct OrientationDegrees(int Degrees);

public sealed class ExtractedThesisDocumentInfo
{
    public required ThesisDocumentType Type { get; init; }
    public required DocumentLanguage DocumentLanguage { get; init; }
    public string? StudentName { get; init; }
    public string? ThesisTitle { get; init; }
    public OrientationDegrees Orientation { get; init; }
}

internal readonly record struct RecognizedPageCandidate
{
    private static readonly Regex WhitespaceRegex =
        new(@"\s+", RegexOptions.Compiled);

    private static readonly Regex SpecialtyCodeRegex =
        new(@"\b\d{4}\.\d\b", RegexOptions.Compiled);

    private static readonly Regex FormularAuthorRegex =
        new(
            @"Autorul\s+tezei/proiectului/lucrării\s+(?<name>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DeclarationTitleRegex =
        new(
            @"\btitlul\s+(?<title>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private RecognizedPageCandidate(
        DocumentLanguage language,
        ThesisDocumentType documentType,
        string? studentName,
        string? thesisTitle,
        float score)
    {
        Language = language;
        DocumentType = documentType;
        StudentName = studentName;
        ThesisTitle = thesisTitle;
        Score = score;
    }

    public DocumentLanguage Language { get; }
    public ThesisDocumentType DocumentType { get; }
    public string? StudentName { get; }
    public string? ThesisTitle { get; }
    public float Score { get; }

    public static RecognizedPageCandidate Create(
        DocumentLanguage language,
        string text,
        float confidence)
    {
        var lines = NormalizeLines(text);
        var normalizedText = string.Join('\n', lines);
        var documentType = DetectDocumentType(normalizedText);
        var studentName = ExtractStudentName(documentType, lines);
        var thesisTitle = ExtractThesisTitle(documentType, lines);

        var score = confidence;
        score += ScoreLanguage(language, normalizedText);
        if (documentType is not null)
        {
            score += 40;
        }

        if (!string.IsNullOrWhiteSpace(studentName))
        {
            score += 25;
        }

        return new(
            language: language,
            documentType: documentType,
            studentName: studentName,
            thesisTitle: thesisTitle,
            score: score);
    }

    private static string[] NormalizeLines(string text)
    {
        return text
            .Replace('\u00A0', ' ')
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n')
            .Select(x => WhitespaceRegex.Replace(x, " ").Trim())
            .Where(x => x.Length != 0)
            .ToArray();
    }

    private static ThesisDocumentType DetectDocumentType(string text)
    {
        if (ContainsAny(text,
                "DECLARAȚIE PRIVIND CONTRIBUȚIA",
                "DECLARATIE PRIVIND CONTRIBUTIA",
                "UTILIZAREA INSTRUMENTELOR DE INTELIGEN",
                "Subsemnatul"))
        {
            return ThesisDocumentType.Declaration;
        }

        if (ContainsAny(text,
                "FORMULAR DE EVALUARE A ORIGINALIT",
                "VERIFICAREA ANTIPLAGIAT",
                "Indicatorii din raportul de similitudine"))
        {
            return ThesisDocumentType.Formular;
        }

        if (ContainsAny(text,
                "AVIZ",
                "RECENZIE",
                "REFERAT")
            && ContainsAny(text, "student", "студент", "tezei", "работ"))
        {
            return ThesisDocumentType.Aviz;
        }

        if (ContainsAny(text,
                "UNIVERSITATEA DE STAT",
                "FACULTATEA DE MATEMATIC",
                "ГОСУДАРСТВЕННЫЙ УНИВЕРСИТЕТ",
                "ФАКУЛЬТЕТ МАТЕМАТИКИ",
                "DEPARTAMENTUL",
                "ДЕПАРТАМЕНТ")
            && ContainsAny(text, "licen", "master", "Лицен", "Диплом"))
        {
            return ThesisDocumentType.TitlePage;
        }

        return ThesisDocumentType.None;
    }

    private static string? ExtractStudentName(ThesisDocumentType? documentType, string[] lines)
    {
        return documentType switch
        {
            ThesisDocumentType.TitlePage => ExtractTitlePageStudentName(lines),
            ThesisDocumentType.Formular => ExtractFormularStudentName(lines),
            ThesisDocumentType.Declaration => ExtractDeclarationStudentName(lines),
            ThesisDocumentType.Aviz => ExtractFormularStudentName(lines),
            _ => null,
        };
    }

    private static string? ExtractTitlePageStudentName(string[] lines)
    {
        var departmentIndex = Array.FindIndex(lines, line =>
            ContainsAny(line, "DEPARTAMENTUL", "ДЕПАРТАМЕНТ")
            && !ContainsAny(line, "Director", "Șef", "Sef", "Руководитель", "Зав.", "Заведующий"));

        if (departmentIndex >= 0)
        {
            foreach (var line in lines.Skip(departmentIndex + 1).Take(8))
            {
                var name = CleanPersonName(line);
                if (name is not null && LooksLikePersonName(name))
                {
                    return name;
                }
            }
        }

        var specialtyIndex = Array.FindIndex(lines, line => SpecialtyCodeRegex.IsMatch(line));
        if (specialtyIndex > 0)
        {
            for (var i = specialtyIndex - 1; i >= Math.Max(0, specialtyIndex - 8); i--)
            {
                var name = CleanPersonName(lines[i]);
                if (name is not null && LooksLikePersonName(name))
                {
                    return name;
                }
            }
        }

        var authorLine = FindLineContaining(lines, "Autor:");
        if (authorLine is not null)
        {
            var afterLabel = authorLine[(authorLine.IndexOf("Autor:", StringComparison.OrdinalIgnoreCase) + "Autor:".Length)..];
            var fromAuthor = CleanPersonName(afterLabel);
            if (fromAuthor is not null)
            {
                return fromAuthor;
            }
        }

        var russianAuthorLine = FindLineContaining(lines, "Автор:");
        if (russianAuthorLine is not null)
        {
            var afterLabel = russianAuthorLine[(russianAuthorLine.IndexOf("Автор:", StringComparison.OrdinalIgnoreCase) + "Автор:".Length)..];
            var fromAuthor = CleanPersonName(afterLabel);
            if (fromAuthor is not null)
            {
                return fromAuthor;
            }
        }

        return null;
    }

    private static string? ExtractFormularStudentName(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var match = FormularAuthorRegex.Match(line);
            if (match.Success)
            {
                var name = CleanPersonName(match.Groups["name"].Value);
                if (name is not null)
                {
                    return name;
                }
            }

            if (!line.Contains("Autorul tezei/proiectului/lucrării", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var candidateLine in lines.Skip(i + 1).Take(6))
            {
                if (candidateLine.Contains("Titlul tezei/proiectului/lucrării", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                var name = CleanPersonName(candidateLine);
                if (name is not null && LooksLikePersonName(name))
                {
                    return name;
                }
            }
        }

        return null;
    }

    private static string? ExtractDeclarationStudentName(string[] lines)
    {
        var line = lines.FirstOrDefault(x =>
            x.Contains("Subsemnat", StringComparison.OrdinalIgnoreCase));
        if (line is null)
        {
            return null;
        }

        var afterLabel = line.Contains(')')
            ? line[(line.IndexOf(')') + 1)..]
            : line;
        var beforeAuthor = afterLabel.Split("autor", StringSplitOptions.TrimEntries)[0];
        var name = CleanPersonName(beforeAuthor);
        return name is not null && LooksLikePersonName(name) ? name : null;
    }

    private static string? ExtractThesisTitle(ThesisDocumentType? documentType, string[] lines)
    {
        return documentType switch
        {
            ThesisDocumentType.TitlePage => ExtractTitlePageThesisTitle(lines),
            ThesisDocumentType.Formular => ExtractFormularThesisTitle(lines),
            ThesisDocumentType.Declaration => ExtractDeclarationThesisTitle(lines),
            _ => null,
        };
    }

    private static string? ExtractTitlePageThesisTitle(string[] lines)
    {
        var studentName = ExtractTitlePageStudentName(lines);
        if (studentName is null)
        {
            return null;
        }

        var authorIndex = Array.FindIndex(lines, line =>
            CleanPersonName(line)?.Equals(studentName, StringComparison.OrdinalIgnoreCase) == true);
        var specialtyIndex = Array.FindIndex(lines, line => SpecialtyCodeRegex.IsMatch(line));
        if (authorIndex < 0 || specialtyIndex <= authorIndex)
        {
            return null;
        }

        var titleLines = lines
            .Skip(authorIndex + 1)
            .Take(specialtyIndex - authorIndex - 1)
            .Select(CleanTitleLine)
            .Where(x => x.Length != 0)
            .ToArray();

        return titleLines.Length == 0 ? null : string.Join(" ", titleLines);
    }

    private static string? ExtractFormularThesisTitle(string[] lines)
    {
        var titleIndex = Array.FindIndex(lines, line =>
            line.Contains("Titlul tezei/proiectului/lucrării", StringComparison.OrdinalIgnoreCase));
        if (titleIndex < 0)
        {
            return null;
        }

        var titleLines = new List<string>();
        var firstLine = lines[titleIndex];
        var labelIndex = firstLine.IndexOf("Titlul tezei/proiectului/lucrării", StringComparison.OrdinalIgnoreCase);
        if (labelIndex >= 0)
        {
            var sameLine = firstLine[(labelIndex + "Titlul tezei/proiectului/lucrării".Length)..];
            if (!string.IsNullOrWhiteSpace(sameLine))
            {
                titleLines.Add(CleanTitleLine(sameLine));
            }
        }

        foreach (var line in lines.Skip(titleIndex + 1).Take(3))
        {
            if (ContainsAny(line, "Conducător", "Data raportului"))
            {
                break;
            }

            titleLines.Add(CleanTitleLine(line));
        }

        titleLines.RemoveAll(x => x.Length == 0);
        return titleLines.Count == 0 ? null : string.Join(" ", titleLines);
    }

    private static string? ExtractDeclarationThesisTitle(string[] lines)
    {
        var line = lines.FirstOrDefault(x =>
            x.Contains("titlul", StringComparison.OrdinalIgnoreCase));
        if (line is null)
        {
            return null;
        }

        var match = DeclarationTitleRegex.Match(line);
        return match.Success ? CleanTitleLine(match.Groups["title"].Value) : null;
    }

    private static float ScoreLanguage(DocumentLanguage language, string text)
    {
        var score = 0;
        switch (language)
        {
            case DocumentLanguage.Ro:
                if (ContainsAny(text, "UNIVERSITATEA", "FACULTATEA", "DEPARTAMENTUL", "DECLARAȚIE", "Conducător"))
                {
                    score += 35;
                }
                if (Regex.IsMatch(text, @"[ĂÂÎȘȚăâîșț]"))
                {
                    score += 10;
                }
                break;

            case DocumentLanguage.Ru:
                if (ContainsAny(text, "ГОСУДАРСТВЕННЫЙ", "ФАКУЛЬТЕТ", "ДЕПАРТАМЕНТ", "Автор", "Научный"))
                {
                    score += 35;
                }
                if (Regex.IsMatch(text, @"[А-Яа-яЁё]"))
                {
                    score += 10;
                }
                break;
        }

        return score;
    }

    private static string? FindLineContaining(string[] lines, string value)
    {
        return lines.FirstOrDefault(line =>
            line.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ContainsAny(string text, params string[] values)
    {
        return values.Any(value =>
            text.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

    private static string CleanTitleLine(string value)
    {
        return WhitespaceRegex
            .Replace(value.Replace('_', ' '), " ")
            .Trim()
            .Trim('„', '“', '”', '"', '«', '»', ',', '.', ':', ';');
    }

    private static string? CleanPersonName(string value)
    {
        var withoutGroup = Regex.Replace(
            value,
            @"\b(?:gr\.?|grupa|группа|DJ|IA|IAFR|MI|MI\d*)\s*[-A-ZА-Я0-9]*\b.*$",
            "",
            RegexOptions.IgnoreCase);
        var lettersOnly = Regex.Replace(
            withoutGroup,
            @"[^\p{L}\s'\-]+",
            " ");
        var words = WhitespaceRegex
            .Replace(lettersOnly, " ")
            .Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length > 1)
            .Where(word => !IsPersonNameNoiseWord(word))
            .ToArray();

        if (words.Length < 2)
        {
            return null;
        }

        if (words.Length > 4)
        {
            words = words[^4..];
        }

        var name = string.Join(' ', words);
        return LooksLikePersonName(name) ? name : null;
    }

    private static bool LooksLikePersonName(string value)
    {
        if (value.Length is < 4 or > 80)
        {
            return false;
        }

        if (ContainsAny(value,
                "UNIVERSITATEA",
                "FACULTATEA",
                "DEPARTAMENT",
                "MOLDOVA",
                "LICEN",
                "MASTER",
                "TEZ",
                "LUCR",
                "ДЕПАРТАМЕНТ",
                "ФАКУЛЬТЕТ",
                "РАБОТ",
                "УНИВЕРСИТЕТ"))
        {
            return false;
        }

        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 2 and <= 4;
    }

    private static bool IsPersonNameNoiseWord(string word)
    {
        return word.Equals("Autor", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Автор", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Conducător", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Coordonator", StringComparison.OrdinalIgnoreCase)
               || word.Equals("științific", StringComparison.OrdinalIgnoreCase)
               || word.Equals("ştiinţific", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Научный", StringComparison.OrdinalIgnoreCase)
               || word.Equals("руководитель", StringComparison.OrdinalIgnoreCase)
               || word.Equals("semnatura", StringComparison.OrdinalIgnoreCase)
               || word.Equals("semnătură", StringComparison.OrdinalIgnoreCase)
               || word.Equals("подпись", StringComparison.OrdinalIgnoreCase)
               || word.Equals("student", StringComparison.OrdinalIgnoreCase)
               || word.Equals("din", StringComparison.OrdinalIgnoreCase)
               || word.Equals("grupa", StringComparison.OrdinalIgnoreCase)
               || word.Equals("doctor", StringComparison.OrdinalIgnoreCase)
               || word.Equals("conf", StringComparison.OrdinalIgnoreCase)
               || word.Equals("univ", StringComparison.OrdinalIgnoreCase)
               || word.Equals("universitar", StringComparison.OrdinalIgnoreCase)
               || word.Equals("universitatea", StringComparison.OrdinalIgnoreCase)
               || word.Equals("ассистент", StringComparison.OrdinalIgnoreCase)
               || word.Equals("университета", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class RecognizerPoolPolicy(IServiceProvider sp) 
    : PooledObjectPolicy<ScannedThesisDocumentsRecognizer>
{
    public override ScannedThesisDocumentsRecognizer Create()
    {
        return sp.GetRequiredService<ScannedThesisDocumentsRecognizer>();
    }

    public override bool Return(ScannedThesisDocumentsRecognizer obj)
    {
        return false;
    }
}

public sealed class LimitedPool<T>(PooledObjectPolicy<T> policy, int count)
    where T : class
{
    private DefaultObjectPool<T> _pool = new(policy, maximumRetained: count);
    private readonly SemaphoreSlim _semaphore = new(count, count); 

    public async ValueTask<Helper> Rent(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            var v = _pool.Get();
            return new(this, v);
        }
        catch 
        {
            _semaphore.Release();
            throw;
        }
    }

    public readonly struct Helper : IDisposable
    {
        private readonly LimitedPool<T> _self;
        private readonly T _value;

        internal Helper(LimitedPool<T> self, T value)
        {
            _self = self;
            _value = value;
        }

        public T Value => _value;

        public void Dispose()
        {
            _self._pool.Return(Value);
            _self._semaphore.Release();
        }
    }
}
