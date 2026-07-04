using DocumentDatabase;
using DocumentDatabase.Persistence.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using Microsoft.Extensions.Options;
using ScheduleLib.Helper;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tesseract;

public sealed class ScannedThesisDocumentsRecognizer : IDisposable
{
    private readonly OneForEachEnumMemberArray<DocumentLanguage, TesseractEngine> _languageEngines;
    private readonly TesseractEngine _osdEngine;
    private readonly double _acceptedOrientationAccuracy;

    public ScannedThesisDocumentsRecognizer(
        IOptions<ScannedThesisDocumentsRecognizerSettings> opts)
    {
        var settings = opts.Value;
        _languageEngines = new();
        foreach (var e in _languageEngines)
        {
            string language = e.Key switch
            {
                DocumentLanguage.Ru => "rus+eng",
                DocumentLanguage.Ro => "ron",
                _ => throw new NotSupportedException(),
            };
            var engine = new TesseractEngine(settings.TesseractTrainedModelsDataPath, language, settings.EngineMode);
            e.Value = engine;
        }

        _osdEngine = new TesseractEngine(settings.TesseractTrainedModelsDataPath, "osd", settings.EngineMode);
        _acceptedOrientationAccuracy = settings.AcceptedOrentationResultAccuracy;
    }

    public void Dispose()
    {
        foreach (var x in _languageEngines)
        {
            x.Value.Dispose();
        }

        _osdEngine.Dispose();
    }

    public ValueTask<ExtractedThesisDocumentInfo> Recognize(
        string filePath,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        using var pix = Pix.LoadFromFile(filePath);

        var orientation = DetectOrientation(pix);
        using var readablePix = RotateToReadableOrientation(pix, orientation);

        RecognizedPageCandidate bestCandidate = default;
        foreach (var (language, engine) in _languageEngines)
        {
            using var textPage = engine.Process(readablePix, PageSegMode.Auto);
            var pageData = OcrPageData.Create(
                text: textPage.GetText(),
                tsvText: textPage.GetTsvText(pageNum: 0),
                meanConfidence: textPage.GetMeanConfidence());
            var candidate = RecognizedPageCandidate.Create(
                language: language,
                pageData: pageData);

            if (candidate.Score > bestCandidate.Score)
            {
                bestCandidate = candidate;
            }
        }

        var ret = new ExtractedThesisDocumentInfo()
        {
            DocumentLanguage = bestCandidate.Language,
            Type = bestCandidate.DocumentType,
            Orientation = orientation,
            StudentName = bestCandidate.StudentName,
            ThesisTitle = bestCandidate.ThesisTitle,
        };
        return new(ret);
    }

    private OrientationDegrees DetectOrientation(Pix pix)
    {
        try
        {
            using var osdPage = _osdEngine.Process(pix, PageSegMode.OsdOnly);
            osdPage.DetectBestOrientation(out int degrees, out float confidence);
            if (confidence < _acceptedOrientationAccuracy)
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
        return pix.Rotate(orientation.Radians);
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
    public double AcceptedOrentationResultAccuracy { get; set; } = 1;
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

public readonly record struct OrientationDegrees(int Degrees)
{
    public float Radians => float.DegreesToRadians(Degrees);
}

public readonly record struct ExtractedThesisDocumentInfo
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

    internal static readonly Regex SpecialtyCodeRegex =
        new(@"\b\d{4}\.\d\b", RegexOptions.Compiled);

    private static readonly Regex FormularAuthorRegex =
        new(
            @"Autorul\s+tezei/proiectului/lucrării\s+(?<name>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DeclarationTitleRegex =
        new(
            @"\btitlul\s+(?<title>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RussianAvizAuthorRegex =
        new(
            @"Разработан\p{L}*\s+студент\p{L}*\s*:?\s*(?<name>.+)$",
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
        OcrPageData pageData)
    {
        var lines = NormalizeLines(pageData.Text);
        var normalizedText = string.Join('\n', lines);
        var documentTypeEvidence = DetectDocumentType(pageData, normalizedText);
        var documentType = documentTypeEvidence.Type;
        var studentName = FilterStudentName(
            ExtractStudentName(documentType, lines),
            pageData);
        var thesisTitle = FilterThesisTitle(
            documentType,
            ExtractThesisTitle(documentType, lines),
            pageData);

        var score = pageData.Quality.Score;
        score += ScoreLanguage(language, pageData, normalizedText);
        score += documentTypeEvidence.Score;
        if (documentType != ThesisDocumentType.None)
        {
            score += 35;
        }

        Debug.Assert(studentName != "");
        if (studentName != null)
        {
            score += 20;
        }

        if (thesisTitle != null)
        {
            score += 10;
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

    private static DocumentTypeEvidence DetectDocumentType(OcrPageData pageData, string text)
    {
        var scores = OneForEach.Enum<ThesisDocumentType>().CreateArray<float>();

        AddAnchor(
            scores,
            type: ThesisDocumentType.Declaration,
            text: text,
            score: 55,
            phrases:
            [
                "DECLARAȚIE PRIVIND CONTRIBUȚIA",
                "DECLARATIE PRIVIND CONTRIBUTIA",
            ]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Declaration,
            text: text,
            score: 30,
            phrases: ["UTILIZAREA INSTRUMENTELOR DE INTELIGEN"]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Declaration,
            text: text,
            score: 25,
            phrases: ["Subsemnatul", "Subsemnata"]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Declaration,
            text: text,
            score: 15,
            phrases: ["declar pe propria", "autor / autoare"]);

        AddAnchor(
            scores,
            type: ThesisDocumentType.Formular,
            text: text,
            score: 55,
            phrases: ["FORMULAR DE EVALUARE A ORIGINALIT"]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Formular,
            text: text,
            score: 45,
            phrases: ["VERIFICAREA ANTIPLAGIAT"]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Formular,
            text: text,
            score: 35,
            phrases: ["Indicatorii din raportul de similitudine"]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Formular,
            text: text,
            score: 20,
            phrases:
            [
                "Autorul tezei/proiectului/lucrării",
                "Titlul tezei/proiectului/lucrării",
            ]);

        AddAnchor(
            scores,
            type: ThesisDocumentType.Aviz,
            text: text,
            score: 50,
            phrases:
            [
                "AVIZ",
                "RECENZIE",
                "REFERAT",
                "Отзыв руководителя",
                "ОТЗЫВ РУКОВОДИТЕЛЯ",
                "РЕЦЕНЗИЯ",
            ]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.Aviz,
            text: text,
            score: 25,
            phrases:
            [
                "student",
                "студент",
                "Разработанной студентом",
                "Разработанной студентом:",
                "tezei",
                "работ",
                "диссертац",
            ]);

        AddAnchor(
            scores,
            type: ThesisDocumentType.TitlePage,
            text: text,
            score: 25,
            phrases:
            [
                "UNIVERSITATEA DE STAT",
                "ГОСУДАРСТВЕННЫЙ УНИВЕРСИТЕТ",
                "МОЛДАВСКИЙ ГОСУДАРСТВЕННЫЙ",
            ]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.TitlePage,
            text: text,
            score: 20,
            phrases:
            [
                "FACULTATEA DE MATEMATIC",
                "ФАКУЛЬТЕТ МАТЕМАТИКИ",
                "ФАКУЛЬТЕТ",
            ]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.TitlePage,
            text: text,
            score: 15,
            phrases: ["DEPARTAMENTUL", "DEPARTAMENT", "ДЕПАРТАМЕНТ"]);
        AddAnchor(
            scores,
            type: ThesisDocumentType.TitlePage,
            text: text,
            score: 15,
            phrases:
            [
                "licen",
                "master",
                "Лицен",
                "Диплом",
                "Бакалавр",
                "работа",
            ]);
        if (pageData.HasSpecialtyCode)
        {
            scores[ThesisDocumentType.TitlePage] += 15;
        }

        var bestType = ThesisDocumentType.None;
        var bestScore = 0f;
        foreach (var score in scores)
        {
            if (score.Key == ThesisDocumentType.None)
            {
                continue;
            }

            if (score.Value > bestScore)
            {
                bestType = score.Key;
                bestScore = score.Value;
            }
        }

        return bestScore >= 50
            ? new(Type: bestType, Score: bestScore)
            : new(Type: ThesisDocumentType.None, Score: 0);
    }

    private static string? ExtractStudentName(ThesisDocumentType? documentType, string[] lines)
    {
        return documentType switch
        {
            ThesisDocumentType.TitlePage => ExtractTitlePageStudentName(lines),
            ThesisDocumentType.Formular => ExtractFormularStudentName(lines),
            ThesisDocumentType.Declaration => ExtractDeclarationStudentName(lines),
            ThesisDocumentType.Aviz => ExtractAvizStudentName(lines),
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

    private static string? ExtractAvizStudentName(string[] lines)
    {
        foreach (var line in lines)
        {
            var russianMatch = RussianAvizAuthorRegex.Match(line);
            if (russianMatch.Success)
            {
                var name = CleanPersonName(russianMatch.Groups["name"].Value);
                if (name is not null)
                {
                    return name;
                }
            }

            if (!ContainsAny(line, "student", "студент"))
            {
                continue;
            }

            var afterLabel = line;
            var colonIndex = line.IndexOf(':');
            if (colonIndex >= 0)
            {
                afterLabel = line[(colonIndex + 1)..];
            }

            var fromLine = CleanPersonName(afterLabel);
            if (fromLine is not null)
            {
                return fromLine;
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
            ThesisDocumentType.Aviz => ExtractAvizThesisTitle(lines),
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
        var titleIndex = Array.FindIndex(lines, x =>
            x.Contains("titlul", StringComparison.OrdinalIgnoreCase));
        if (titleIndex < 0)
        {
            return null;
        }

        var titleLines = new List<string>();
        for (var i = titleIndex; i < Math.Min(lines.Length, titleIndex + 4); i++)
        {
            var line = lines[i];
            if (i == titleIndex)
            {
                var match = DeclarationTitleRegex.Match(line);
                if (match.Success)
                {
                    line = match.Groups["title"].Value;
                }
                else
                {
                    var labelIndex = line.IndexOf("titlul", StringComparison.OrdinalIgnoreCase);
                    line = labelIndex >= 0
                        ? line[(labelIndex + "titlul".Length)..]
                        : line;
                }
            }

            var stop = false;
            var declarIndex = line.IndexOf("declar", StringComparison.OrdinalIgnoreCase);
            if (declarIndex >= 0)
            {
                line = line[..declarIndex];
                stop = true;
            }

            var cleanLine = CleanTitleLine(line);
            if (cleanLine.Length != 0)
            {
                titleLines.Add(cleanLine);
            }

            if (stop)
            {
                break;
            }
        }

        return titleLines.Count == 0 ? null : string.Join(" ", titleLines);
    }

    private static string? ExtractAvizThesisTitle(string[] lines)
    {
        var titleIndex = Array.FindIndex(lines, line =>
            ContainsAny(line, " на тему", "На тему", "pe tema", "tema"));
        if (titleIndex < 0)
        {
            return null;
        }

        var titleLines = new List<string>();
        for (var i = titleIndex; i < Math.Min(lines.Length, titleIndex + 5); i++)
        {
            var line = lines[i];
            if (i == titleIndex)
            {
                foreach (var label in new[] { " на тему", "На тему", "pe tema", "tema" })
                {
                    var labelIndex = line.IndexOf(label, StringComparison.OrdinalIgnoreCase);
                    if (labelIndex >= 0)
                    {
                        line = line[(labelIndex + label.Length)..];
                        break;
                    }
                }
            }

            if (ContainsAny(line, "Разработан", "Руководитель", "studentom", "student"))
            {
                break;
            }

            var cleanLine = CleanTitleLine(line);
            if (cleanLine.Length != 0)
            {
                titleLines.Add(cleanLine);
            }
        }

        return titleLines.Count == 0 ? null : string.Join(" ", titleLines);
    }

    private static float ScoreLanguage(DocumentLanguage language, OcrPageData pageData, string text)
    {
        var score = 0f;
        switch (language)
        {
            case DocumentLanguage.Ro:
                score += 45 * (pageData.Quality.LatinLetterRatio - pageData.Quality.CyrillicLetterRatio);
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
                score += 45 * (pageData.Quality.CyrillicLetterRatio - pageData.Quality.LatinLetterRatio);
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

    private static string? FilterStudentName(string? name, OcrPageData pageData)
    {
        if (name is null)
        {
            return null;
        }

        var metric = pageData.MeasureText(name);
        return metric.MatchedTokenRatio >= 0.65f && metric.MeanConfidence >= 50
            ? name
            : null;
    }

    private static string? FilterThesisTitle(
        ThesisDocumentType documentType,
        string? title,
        OcrPageData pageData)
    {
        if (title is null)
        {
            return null;
        }

        var metric = pageData.MeasureText(title);
        var minimumTokenCount = documentType == ThesisDocumentType.Declaration ? 4 : 3;
        return metric.MatchedTokenCount >= minimumTokenCount
               && metric.MatchedTokenRatio >= 0.55f
               && metric.MeanConfidence >= 45
            ? title
            : null;
    }

    private static void AddAnchor(
        OneForEachEnumMemberArray<ThesisDocumentType, float> scores,
        ThesisDocumentType type,
        string text,
        float score,
        params string[] phrases)
    {
        if (ContainsAny(text, phrases))
        {
            scores[type] += score;
        }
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
               || word.Equals("autoare", StringComparison.OrdinalIgnoreCase)
               || word.Equals("autorului", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Subsemnatul", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Subsemnata", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Conducător", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Coordonator", StringComparison.OrdinalIgnoreCase)
               || word.Equals("științific", StringComparison.OrdinalIgnoreCase)
               || word.Equals("ştiinţific", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Научный", StringComparison.OrdinalIgnoreCase)
               || word.Equals("руководитель", StringComparison.OrdinalIgnoreCase)
               || word.Equals("semnatura", StringComparison.OrdinalIgnoreCase)
               || word.Equals("semnătură", StringComparison.OrdinalIgnoreCase)
               || word.Equals("подпись", StringComparison.OrdinalIgnoreCase)
               || word.Equals("de", StringComparison.OrdinalIgnoreCase)
               || word.Equals("cu", StringComparison.OrdinalIgnoreCase)
               || word.Equals("și", StringComparison.OrdinalIgnoreCase)
               || word.Equals("si", StringComparison.OrdinalIgnoreCase)
               || word.Equals("student", StringComparison.OrdinalIgnoreCase)
               || word.Equals("titlul", StringComparison.OrdinalIgnoreCase)
               || word.Equals("tezei", StringComparison.OrdinalIgnoreCase)
               || word.Equals("proiectului", StringComparison.OrdinalIgnoreCase)
               || word.Equals("lucrării", StringComparison.OrdinalIgnoreCase)
               || word.Equals("lucrarii", StringComparison.OrdinalIgnoreCase)
               || word.Equals("diplomă", StringComparison.OrdinalIgnoreCase)
               || word.Equals("diploma", StringComparison.OrdinalIgnoreCase)
               || word.Equals("licență", StringComparison.OrdinalIgnoreCase)
               || word.Equals("licenta", StringComparison.OrdinalIgnoreCase)
               || word.Equals("dezvoltarea", StringComparison.OrdinalIgnoreCase)
               || word.Equals("elaborarea", StringComparison.OrdinalIgnoreCase)
               || word.Equals("crearea", StringComparison.OrdinalIgnoreCase)
               || word.Equals("analiza", StringComparison.OrdinalIgnoreCase)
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

internal sealed class OcrPageData
{
    private OcrPageData(
        string text,
        OcrWord[] words,
        OcrQualityMetrics quality)
    {
        Text = text;
        Words = words;
        Quality = quality;
        HasSpecialtyCode = words.Any(word => RecognizedPageCandidate.SpecialtyCodeRegex.IsMatch(word.Text));
    }

    public string Text { get; }
    public OcrWord[] Words { get; }
    public OcrQualityMetrics Quality { get; }
    public bool HasSpecialtyCode { get; }

    public static OcrPageData Create(
        string text,
        string tsvText,
        float meanConfidence)
    {
        var words = ParseWords(tsvText);
        var quality = OcrQualityMetrics.Create(
            words: words,
            fallbackMeanConfidence: meanConfidence);
        return new(
            text: text,
            words: words,
            quality: quality);
    }

    public TextMatchMetric MeasureText(string text)
    {
        var tokens = Tokenize(text);
        if (tokens.Length == 0)
        {
            return TextMatchMetric.Empty;
        }

        var best = TextMatchMetric.Empty with { TokenCount = tokens.Length };
        for (var startIndex = 0; startIndex < Words.Length; startIndex++)
        {
            if (!WordMatchesToken(Words[startIndex].NormalizedText, tokens[0]))
            {
                continue;
            }

            var confidence = Words[startIndex].Confidence;
            var matchedTokenCount = 1;
            var nextWordIndex = startIndex + 1;
            foreach (var token in tokens.Skip(1))
            {
                var matchIndex = FindNextTokenMatch(
                    token: token,
                    startWordIndex: nextWordIndex,
                    maxSkippedWords: 6);
                if (matchIndex < 0)
                {
                    break;
                }

                confidence += Words[matchIndex].Confidence;
                matchedTokenCount++;
                nextWordIndex = matchIndex + 1;
            }

            var current = new TextMatchMetric(
                TokenCount: tokens.Length,
                MatchedTokenCount: matchedTokenCount,
                MeanConfidence: confidence / matchedTokenCount);
            if (current.MatchedTokenCount > best.MatchedTokenCount
                || current.MatchedTokenCount == best.MatchedTokenCount
                && current.MeanConfidence > best.MeanConfidence)
            {
                best = current;
            }
        }

        return best;
    }

    private static OcrWord[] ParseWords(string tsvText)
    {
        var words = new List<OcrWord>();
        foreach (var line in tsvText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var columns = line.Split('\t');
            if (columns.Length < 12
                || !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
                || level != 5
                || !float.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence))
            {
                continue;
            }

            var text = columns[11].Trim();
            if (text.Length == 0 || !ContainsLetterOrDigit(text))
            {
                continue;
            }

            var normalizedText = NormalizeToken(text);
            if (normalizedText.Length == 0)
            {
                continue;
            }

            words.Add(new(
                Text: text,
                NormalizedText: normalizedText,
                Confidence: Math.Clamp(confidence, 0, 100)));
        }

        return words.ToArray();
    }

    private static string[] Tokenize(string value)
    {
        return Regex
            .Split(value, @"[^\p{L}\p{Nd}]+")
            .Select(NormalizeToken)
            .Where(token => token.Length != 0)
            .ToArray();
    }

    private static string NormalizeToken(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var chars = normalized
            .Where(c =>
                CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
                && char.IsLetterOrDigit(c))
            .Select(char.ToUpperInvariant)
            .ToArray();
        return new string(chars).Normalize(NormalizationForm.FormC);
    }

    private static bool ContainsLetterOrDigit(string value)
    {
        return value.Any(char.IsLetterOrDigit);
    }

    private static bool WordMatchesToken(string word, string token)
    {
        if (word.Equals(token, StringComparison.Ordinal))
        {
            return true;
        }

        return token.Length >= 5
               && word.Length >= 5
               && (word.Contains(token, StringComparison.Ordinal)
                   || token.Contains(word, StringComparison.Ordinal));
    }

    private int FindNextTokenMatch(
        string token,
        int startWordIndex,
        int maxSkippedWords)
    {
        var end = Math.Min(Words.Length, startWordIndex + maxSkippedWords + 1);
        for (var i = startWordIndex; i < end; i++)
        {
            if (WordMatchesToken(Words[i].NormalizedText, token))
            {
                return i;
            }
        }

        return -1;
    }
}

internal readonly record struct OcrWord(
    string Text,
    string NormalizedText,
    float Confidence);

internal readonly record struct OcrQualityMetrics(
    int WordCount,
    float MeanWordConfidence,
    float HighConfidenceWordRatio,
    float LowConfidenceWordRatio,
    float LatinLetterRatio,
    float CyrillicLetterRatio,
    float Score)
{
    public static OcrQualityMetrics Create(
        OcrWord[] words,
        float fallbackMeanConfidence)
    {
        if (words.Length == 0)
        {
            return new(
                WordCount: 0,
                MeanWordConfidence: fallbackMeanConfidence,
                HighConfidenceWordRatio: 0,
                LowConfidenceWordRatio: 1,
                LatinLetterRatio: 0,
                CyrillicLetterRatio: 0,
                Score: fallbackMeanConfidence * 0.25f);
        }

        var meanConfidence = words.Average(word => word.Confidence);
        var highConfidenceWordRatio = words.Count(word => word.Confidence >= 75) / (float)words.Length;
        var lowConfidenceWordRatio = words.Count(word => word.Confidence < 40) / (float)words.Length;
        var latinLetters = words.Sum(word => word.Text.Count(IsLatinLetter));
        var cyrillicLetters = words.Sum(word => word.Text.Count(IsCyrillicLetter));
        var scriptLetters = latinLetters + cyrillicLetters;
        var latinLetterRatio = scriptLetters == 0 ? 0 : latinLetters / (float)scriptLetters;
        var cyrillicLetterRatio = scriptLetters == 0 ? 0 : cyrillicLetters / (float)scriptLetters;
        var wordCountScore = Math.Min(words.Length, 80) * 0.15f;
        var score =
            meanConfidence * 0.35f
            + highConfidenceWordRatio * 25
            - lowConfidenceWordRatio * 20
            + wordCountScore;

        return new(
            WordCount: words.Length,
            MeanWordConfidence: meanConfidence,
            HighConfidenceWordRatio: highConfidenceWordRatio,
            LowConfidenceWordRatio: lowConfidenceWordRatio,
            LatinLetterRatio: latinLetterRatio,
            CyrillicLetterRatio: cyrillicLetterRatio,
            Score: score);
    }

    private static bool IsLatinLetter(char c)
    {
        return c is >= 'A' and <= 'Z'
               || c is >= 'a' and <= 'z'
               || c is >= '\u00C0' and <= '\u024F';
    }

    private static bool IsCyrillicLetter(char c)
    {
        return c is >= '\u0400' and <= '\u052F';
    }
}

internal readonly record struct TextMatchMetric(
    int TokenCount,
    int MatchedTokenCount,
    float MeanConfidence)
{
    public static TextMatchMetric Empty => new(
        TokenCount: 0,
        MatchedTokenCount: 0,
        MeanConfidence: 0);

    public float MatchedTokenRatio => TokenCount == 0 ? 0 : MatchedTokenCount / (float)TokenCount;
}

internal readonly record struct DocumentTypeEvidence(
    ThesisDocumentType Type,
    float Score);

public sealed class RecognizerPoolPolicy 
    : PooledObjectPolicy<ScannedThesisDocumentsRecognizer>, IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    public IServiceProvider ServiceProvider => _scope.ServiceProvider;

    public RecognizerPoolPolicy(IServiceScopeFactory f)
    {
        _scope = f.CreateAsyncScope();
    }

    public override ScannedThesisDocumentsRecognizer Create()
    {
        return ServiceProvider.GetRequiredService<ScannedThesisDocumentsRecognizer>();
    }

    public override bool Return(ScannedThesisDocumentsRecognizer obj)
    {
        return false;
    }

    public ValueTask DisposeAsync()
    {
        return _scope.DisposeAsync();
    }
}

public sealed class LimitedPoolSettings<T>
{
    public int Count { get; set; }
}

public sealed class LimitedPool<T>
    where T : class
{
    public LimitedPool(
        PooledObjectPolicy<T> policy, 
        IOptions<LimitedPoolSettings<T>> options)
    {
        var count = options.Value.Count;
        _pool = new(policy, maximumRetained: count);
        _semaphore = new(count, count); 
    }

    private readonly DefaultObjectPool<T> _pool;
    private readonly SemaphoreSlim _semaphore; 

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

public readonly record struct ClassifiedThesisDocumentImage(
    DocumentId Id,
    ExtractedThesisDocumentInfo Classification);

public readonly record struct ScannedImageBatchClassificationResult(
    List<ClassifiedThesisDocumentImage> Items);

public sealed class ScannedThesisDocumentClassifierRunWriter 
    : IRunWriter<ScannedImageBatchClassificationResult>
{
    public void WriteRunResult(
        TaskExecutionContext context,
        ScannedImageBatchClassificationResult result)
    {
        // TODO: Apply relation to students / theses
    }
}

public sealed class ScannedThesisDocumentClassifierRunLoader
{
    public List<ScannedImageBatchClassificationResult> Get(
        TaskExecutionContext context)
    {
    }
}

public sealed class ScannedThesisDocumentClassifier(
    LimitedPool<ScannedThesisDocumentsRecognizer> _pool,
    IRunWriter<ScannedImageBatchClassificationResult> _runApplicator)
{
    private readonly record struct ImageData(
        ExtractedThesisDocumentInfo Info,
        SplitImage Image);

    public async Task<ScannedImageBatchClassificationResult> Classify(
        TaskExecutionContext context,
        IEnumerable<SplitImage> images)
    {
        var results = new ConcurrentBag<ImageData>();
        await Parallel.ForEachAsync(
            images,
            context.CancellationToken,
            async (im, cancellationToken) => 
        {
            using var recognizer = await _pool.Rent(cancellationToken);
            var image = context.Documents.Get(im.ImageId);
            var output = await recognizer.Value.Recognize(image.FullPath, cancellationToken);
            results.Add(new(output, im));
        });

        var withInferredStudent = results
            .GroupBy(x => x.Image.SourceDocumentId)
            .SelectMany(x => InferDeclarationStudents(x))
            .Select(x => new ClassifiedThesisDocumentImage(x.Image.ImageId, x.Info));

        var result = new ScannedImageBatchClassificationResult(withInferredStudent.ToList());
        _runApplicator.WriteRunResult(context, result);
        return result;
    }

    private static IEnumerable<ImageData> InferDeclarationStudents(
        IEnumerable<ImageData> items)
    {
        using var e = items.GetEnumerator();
        
        ImageData? titlePageRo = null;
        while (e.MoveNext())
        {
            var x = e.Current;

            if (x.Info is 
            {
                Type: ThesisDocumentType.TitlePage,
                DocumentLanguage: DocumentLanguage.Ro,
                StudentName: { },
            })
            {
                titlePageRo = x;
            }

            if (x.Info is 
            {
                Type: ThesisDocumentType.Declaration,
                StudentName: null
            } && titlePageRo.HasValue)
            {
                x = x with
                {
                    Info = x.Info with
                    {
                        StudentName = titlePageRo.Value.Info.StudentName,
                    },
                };
            }

            yield return x;
        }
    }
}
