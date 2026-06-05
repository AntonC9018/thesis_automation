using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ScheduleLib.Helper;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Aviz;

public static class OriginalityReportPdfExtractor
{
    public static OriginalityReportExtraction Extract(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        using var document = PdfDocument.Open(pdfPath);
        var page = document.GetPage(1);
        return Extract(page);
    }

    public static OriginalityReportExtraction Extract(Page page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var wordLines = ExtractWordLines(page);
        var lines = ToTextLines(wordLines);
        var author = ExtractAuthor(wordLines);
        return OriginalityReportParser.Parse(
            lines: lines,
            author: author);
    }

    internal static IReadOnlyList<string> ExtractLines(Page page)
    {
        return ToTextLines(ExtractWordLines(page));
    }

    private static IReadOnlyList<WordLine> ExtractWordLines(Page page)
    {
        var words = page
            .GetWords(NearestNeighbourWordExtractor.Instance)
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .ToList();
        if (words.Count == 0)
        {
            return [];
        }

        var tolerance = CalculateLineTolerance(words);
        var lines = new List<WordLine>();
        foreach (var word in words
                     .OrderByDescending(x => x.BoundingBox.Centroid.Y)
                     .ThenBy(x => x.BoundingBox.Left))
        {
            var centerY = word.BoundingBox.Centroid.Y;
            var line = lines.FirstOrDefault(x => Math.Abs(x.CenterY - centerY) <= tolerance);
            if (line is null)
            {
                lines.Add(new(centerY, word));
            }
            else
            {
                line.Add(word);
            }
        }

        return lines
            .OrderByDescending(x => x.CenterY)
            .ToArray();
    }

    private static IReadOnlyList<string> ToTextLines(IReadOnlyList<WordLine> wordLines)
    {
        return wordLines
            .Select(x => x.Text)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToArray();
    }

    private static string ExtractAuthor(IReadOnlyList<WordLine> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var labelLine = lines[i];
            var authorLabel = labelLine.Words.FirstOrDefault(IsAuthorLabel);
            if (authorLabel is null)
            {
                continue;
            }

            var coordinatorLabel = labelLine.Words
                .Where(word => word.BoundingBox.Left > authorLabel.BoundingBox.Left)
                .Where(IsAuthorColumnRightBoundary)
                .OrderBy(word => word.BoundingBox.Left)
                .FirstOrDefault();
            var rightBoundary = coordinatorLabel is null
                ? double.MaxValue
                : (authorLabel.BoundingBox.Centroid.X + coordinatorLabel.BoundingBox.Centroid.X) / 2;

            for (var valueLineIndex = i + 1; valueLineIndex < Math.Min(lines.Count, i + 4); valueLineIndex++)
            {
                var valueLine = lines[valueLineIndex];
                var authorWords = valueLine.Words
                    .Where(word => word.BoundingBox.Centroid.X < rightBoundary)
                    .OrderBy(word => word.BoundingBox.Left)
                    .Select(word => word.Text)
                    .ToArray();
                if (authorWords.Length > 0)
                {
                    return string.Join(" ", authorWords).Trim();
                }
            }
        }

        throw new InvalidDataException("Could not find the report author.");
    }

    private static bool IsAuthorLabel(Word word)
    {
        return IsNormalizedWord(
            word: word,
            values: ["autor", "author"]);
    }

    private static bool IsAuthorColumnRightBoundary(Word word)
    {
        return IsNormalizedWord(
            word: word,
            values: ["coordonator", "supervisor"]);
    }

    private static bool IsNormalizedWord(
        Word word,
        IReadOnlyCollection<string> values)
    {
        var normalized = NormalizeWord(word.Text);
        return values.Contains(normalized, StringComparer.Ordinal);
    }

    private static string NormalizeWord(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
                && char.IsLetter(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private static double CalculateLineTolerance(List<Word> words)
    {
        var heights = words
            .Select(x => x.BoundingBox.Height)
            .Where(x => x > 0)
            .Order()
            .ToArray();
        if (heights.Length == 0)
        {
            return 2.5;
        }

        var medianHeight = heights[heights.Length / 2];
        return Math.Max(2.5, medianHeight * 0.45);
    }

    private sealed class WordLine(double centerY, Word firstWord)
    {
        private readonly List<Word> _words = [firstWord];

        public double CenterY { get; private set; } = centerY;

        public IReadOnlyList<Word> Words => _words;

        public string Text => string.Join(
            " ",
            _words
                .OrderBy(x => x.BoundingBox.Left)
                .Select(x => x.Text));

        public void Add(Word word)
        {
            CenterY = ((CenterY * _words.Count) + word.BoundingBox.Centroid.Y) / (_words.Count + 1);
            _words.Add(word);
        }
    }
}

public sealed record OriginalityReportExtraction(
    string Author,
    DateOnly ReportDate,
    string? InternalRegistrationNumber,
    string DocumentId,
    SimilarityCoefficientExtraction SimilarityCoefficient1,
    SimilarityCoefficientExtraction SimilarityCoefficient2,
    SimilarityCoefficientExtraction CitCoefficient,
    TechnicalWarningsExtraction TechnicalWarnings)
{
    public void ApplyTo(FormularBuilder formular)
    {
        formular.ReportDate(ReportDate);
        if (!string.IsNullOrWhiteSpace(InternalRegistrationNumber))
        {
            formular.InternalRegistrationNumber(InternalRegistrationNumber);
        }

        formular.ReportDocumentId(DocumentId);

        Action<SimilarityCoefficientExtraction, SimilarityCoefficientBuilderModel> f = (state, model) =>
        {
            model.InitialValue = state.InitialValue;
            model.FinalValue = state.FinalValue;
        };
        formular.SimilarityCoefficient1(SimilarityCoefficient1, f);
        formular.SimilarityCoefficient2(SimilarityCoefficient2, f);
        formular.CitCoefficient(CitCoefficient, f);
        formular.TechnicalWarnings(TechnicalWarnings, (state, model) =>
        {
            state.Values.CopyTo(model);
        });
    }
}

public sealed record SimilarityCoefficientExtraction(string InitialValue, string FinalValue);

public readonly record struct TechnicalWarningsExtraction(OneForEachEnumMemberArray<TechnicalWarningType, int> Values);

internal static class OriginalityReportParser
{
    private static readonly Regex DateRegex = new(@"\b\d{1,2}[./]\d{1,2}[./]\d{4}\b", RegexOptions.Compiled);
    private static readonly Regex DocumentIdRegex = new(@"\b\d{6,}\b", RegexOptions.Compiled);
    private static readonly Regex IntegerRegex = new(@"\b\d+\b", RegexOptions.Compiled);
    private static readonly Regex PercentRegex = new(@"\b\d+(?:[.,]\d+)?\s*%", RegexOptions.Compiled);

    public static OriginalityReportExtraction Parse(
        IReadOnlyList<string> lines,
        string author)
    {
        if (lines.Count == 0)
        {
            throw new InvalidDataException("The PDF page did not contain extractable text.");
        }

        var text = string.Join('\n', lines);
        var metadataText = Slice(text, "Metadate", "Detalii Similitudini");
        var reportDate = ParseReportDate(metadataText);
        var documentId = ParseDocumentId(metadataText, reportDate.RawValue);

        var similarityText = Slice(text, "Detalii Similitudini", "Avertismente");
        var coefficients = ParseCoefficients(similarityText);

        var warningLines = SliceLines(lines, "Avertismente", "Surse");
        var warnings = new TechnicalWarningsExtraction(new()
        {
            [TechnicalWarningType.ForeignAlphabetCharacters] = ParseWarning(warningLines, "caractere din alte alfabete"),
            [TechnicalWarningType.Extensions] = ParseWarning(warningLines, "extinderi"),
            [TechnicalWarningType.MicroSpaces] = ParseWarning(warningLines, "micro spatii"),
            [TechnicalWarningType.WhiteCharacters] = ParseWarning(warningLines, "caractere albe"),
            [TechnicalWarningType.Other] = ParseWarning(warningLines, "parafrazari", "smartmarks"),
        });

        return new OriginalityReportExtraction(
            Author: author,
            ReportDate: reportDate.Value,
            InternalRegistrationNumber: null,
            DocumentId: documentId,
            SimilarityCoefficient1: coefficients.Cs1,
            SimilarityCoefficient2: coefficients.Cs2,
            CitCoefficient: coefficients.Cit,
            TechnicalWarnings: warnings);
    }

    private static ReportDateMatch ParseReportDate(string text)
    {
        var match = DateRegex.Match(text);
        if (!match.Success)
        {
            throw new InvalidDataException("Could not find the report date.");
        }

        var rawValue = match.Value;
        string[] formats =
        [
            "M/d/yyyy",
            "MM/dd/yyyy",
            "M.dd.yyyy",
            "MM.dd.yyyy",
            "d.M.yyyy",
            "dd.MM.yyyy",
            "d/M/yyyy",
            "dd/MM/yyyy",
        ];
        if (!DateOnly.TryParseExact(
                rawValue,
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            throw new InvalidDataException($"Could not parse report date '{rawValue}'.");
        }

        return new(date, rawValue);
    }

    private static string ParseDocumentId(string metadataText, string reportDateText)
    {
        var dateIndex = metadataText.IndexOf(reportDateText, StringComparison.Ordinal);
        var searchText = dateIndex >= 0
            ? metadataText[(dateIndex + reportDateText.Length)..]
            : metadataText;
        var match = DocumentIdRegex.Match(searchText);
        if (!match.Success)
        {
            throw new InvalidDataException("Could not find the report document id.");
        }

        return match.Value;
    }

    private static (SimilarityCoefficientExtraction Cs1, SimilarityCoefficientExtraction Cs2, SimilarityCoefficientExtraction Cit)
        ParseCoefficients(string text)
    {
        var values = PercentRegex
            .Matches(text)
            .Select(x => NormalizePercent(x.Value))
            .ToArray();
        if (values.Length < 3)
        {
            throw new InvalidDataException("Could not find CS1, CS2 and CIT coefficients.");
        }

        if (values.Length >= 6)
        {
            return (
                new(values[0], values[3]),
                new(values[1], values[4]),
                new(values[2], values[5]));
        }

        return (
            new(values[0], values[0]),
            new(values[1], values[1]),
            new(values[2], values[2]));
    }

    private static int ParseWarning(IReadOnlyList<string> lines, params string[] labels)
    {
        var line = lines.FirstOrDefault(x =>
        {
            var normalized = NormalizeText(x);
            return labels.Any(normalized.Contains);
        });
        if (line is null)
        {
            throw new InvalidDataException($"Could not find warning '{labels[0]}'.");
        }

        var values = IntegerRegex
            .Matches(line)
            .Select(x => int.Parse(x.Value, CultureInfo.InvariantCulture))
            .ToArray();
        if (values.Length == 0)
        {
            throw new InvalidDataException($"Could not parse warning value from '{line}'.");
        }

        return values[^1];
    }

    private static string Slice(string text, string start, string end)
    {
        var startIndex = text.IndexOf(start, StringComparison.OrdinalIgnoreCase);
        if (startIndex < 0)
        {
            throw new InvalidDataException($"Could not find report section '{start}'.");
        }

        var contentStart = startIndex + start.Length;
        var endIndex = text.IndexOf(end, contentStart, StringComparison.OrdinalIgnoreCase);
        if (endIndex < 0)
        {
            throw new InvalidDataException($"Could not find report section '{end}'.");
        }

        return text[contentStart..endIndex];
    }

    private static IReadOnlyList<string> SliceLines(IReadOnlyList<string> lines, string start, string end)
    {
        var startIndex = FindLineIndex(lines, start);
        var endIndex = FindLineIndex(lines, end, startIndex + 1);
        return lines
            .Skip(startIndex + 1)
            .Take(endIndex - startIndex - 1)
            .ToArray();
    }

    private static int FindLineIndex(IReadOnlyList<string> lines, string value, int startIndex = 0)
    {
        for (var i = startIndex; i < lines.Count; i++)
        {
            if (lines[i].Contains(value, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new InvalidDataException($"Could not find report section '{value}'.");
    }

    private static string NormalizePercent(string value)
    {
        return Regex.Replace(value, @"\s+", "").Replace(',', '.');
    }

    private static string NormalizeText(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return Regex.Replace(sb.ToString(), @"[^\p{L}\p{Nd}]+", " ").Trim();
    }

    private readonly record struct ReportDateMatch(DateOnly Value, string RawValue);
}
