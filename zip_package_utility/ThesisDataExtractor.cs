using System.Text.RegularExpressions;
using ThesisReview;
using UglyToad.PdfPig;

public sealed record ThesisTitlePageData(
    int PageNumber,
    WrittenThesisLanguage Language,
    string? University,
    string? Faculty,
    string? Department,
    string? Author,
    string? Title,
    string? Specialty,
    string? ThesisType,
    string? DepartmentHead,
    string? ScientificAdvisor,
    string? Group,
    int? Year);

public static class ThesisTitlePageReader
{
    private static readonly Regex YearRegex =
        new(@"\b(20\d{2})\b", RegexOptions.Compiled);

    private static readonly Regex SpecialtyRegex =
        new(@"^\s*\d{4}\.\d+\s+.+$", RegexOptions.Compiled);

    private static readonly Regex GroupRegex =
        new(@"\b(?:[A-Z]{1,3}\d{4}|[А-ЯA-Z]{1,3}\d{4})\b", RegexOptions.Compiled);

    public static IReadOnlyList<ThesisTitlePageData> ReadTitlePages(Stream pdfStream)
    {
        if (pdfStream.CanSeek)
            pdfStream.Position = 0;

        using var document = PdfDocument.Open(pdfStream);

        var result = new List<ThesisTitlePageData>();

        // Only title pages. In these documents: RO title page + RU title page.
        var pagesToRead = Math.Min(2, document.NumberOfPages);

        for (var i = 1; i <= pagesToRead; i++)
        {
            var page = document.GetPage(i);
            var lines = NormalizeLines(page.Text);

            result.Add(ParseTitlePage(i, lines));
        }

        return result;
    }

    private static ThesisTitlePageData ParseTitlePage(int pageNumber, string[] lines)
    {
        var lang = DetectLanguage(lines);

        var university = FirstLineContaining(lines,
            lang == WrittenThesisLanguage.Ru ? "УНИВЕРСИТЕТ" : "UNIVERSITATEA");

        var faculty = FirstLineContaining(lines,
            lang == WrittenThesisLanguage.Ru ? "ФАКУЛЬТЕТ" : "FACULTATEA");

        var department = FirstLineContaining(lines,
            lang == WrittenThesisLanguage.Ru ? "ДЕПАРТАМЕНТ" : "DEPARTAMENT");

        var specialtyIndex = Array.FindIndex(lines, x => SpecialtyRegex.IsMatch(x));
        var specialty = specialtyIndex >= 0 ? lines[specialtyIndex] : null;

        var author = FindAuthor(lines, specialtyIndex);
        var title = FindTitle(lines, author, specialtyIndex);
        var thesisType = specialtyIndex >= 0 && specialtyIndex + 1 < lines.Length
            ? lines[specialtyIndex + 1]
            : null;

        var departmentHead = FindPersonAfterLabel(lines,
            lang == WrittenThesisLanguage.Ru ? "Директор департамента" : "Director de departament",
            lang == WrittenThesisLanguage.Ru ? "Научный руководитель" : "Conducător științific");

        departmentHead ??= FindPersonAfterLabel(lines,
            lang == WrittenThesisLanguage.Ru ? "Директор департамента" : "Șef de departament",
            lang == WrittenThesisLanguage.Ru ? "Научный руководитель" : "Conducător științific");

        var advisor = FindPersonAfterLabel(lines,
            lang == WrittenThesisLanguage.Ru ? "Научный руководитель" : "Conducător științific",
            lang == WrittenThesisLanguage.Ru ? "Автор" : "Autor");

        var authorLine = FindPersonAfterLabel(lines,
            lang == WrittenThesisLanguage.Ru ? "Автор" : "Autor",
            lang == WrittenThesisLanguage.Ru ? "КИШИНЕВ" : "Chișinău");

        var group = lines
            .Select(x => GroupRegex.Match(x))
            .FirstOrDefault(m => m.Success)
            ?.Value;

        var year = lines
            .Select(x => YearRegex.Match(x))
            .FirstOrDefault(m => m.Success) is { Success: true } ym
                ? int.Parse(ym.Groups[1].Value)
                : (int?)null;

        return new ThesisTitlePageData(
            pageNumber,
            lang,
            university,
            faculty,
            department,
            author,
            title,
            specialty,
            thesisType,
            departmentHead,
            advisor,
            group,
            year
        );
    }

    private static string[] NormalizeLines(string text)
    {
        return text
            .Replace('\u00A0', ' ')
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n')
            .Select(x => Regex.Replace(x, @"\s+", " ").Trim())
            .Where(x => x.Length != 0)
            .ToArray();
    }

    private static WrittenThesisLanguage DetectLanguage(string[] lines)
    {
        return lines.Any(x => Regex.IsMatch(x, @"[А-Яа-яЁё]")) 
            ? WrittenThesisLanguage.Ru 
            : WrittenThesisLanguage.Ro;
    }

    private static string? FirstLineContaining(string[] lines, string value)
    {
        return lines.FirstOrDefault(x =>
            x.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindAuthor(string[] lines, int specialtyIndex)
    {
        if (specialtyIndex <= 0)
            return null;

        // Author is usually the last short line before the thesis title block.
        for (var i = specialtyIndex - 1; i >= 0; i--)
        {
            var line = TrimQuotes(lines[i]);

            if (line.Length < 80 &&
                !line.Contains("UNIVERSITATEA", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("FACULTATEA", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("DEPARTAMENT", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("УНИВЕРСИТЕТ", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("ФАКУЛЬТЕТ", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("ДЕПАРТАМЕНТ", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }
        }

        return null;
    }

    private static string? FindTitle(string[] lines, string? author, int specialtyIndex)
    {
        if (specialtyIndex <= 0 || author is null)
            return null;

        var authorIndex = Array.FindIndex(lines, x =>
            TrimQuotes(x).Equals(author, StringComparison.OrdinalIgnoreCase));

        if (authorIndex < 0)
            return null;

        var titleLines = lines
            .Skip(authorIndex + 1)
            .Take(specialtyIndex - authorIndex - 1)
            .Select(TrimQuotes)
            .Where(x => x.Length != 0)
            .ToArray();

        return titleLines.Length == 0
            ? null
            : string.Join(" ", titleLines);
    }

    private static string? FindPersonAfterLabel(string[] lines, string label, string nextLabel)
    {
        var start = Array.FindIndex(lines, x =>
            x.Contains(label, StringComparison.OrdinalIgnoreCase));

        if (start < 0)
            return null;

        var end = Array.FindIndex(lines, start + 1, x =>
            x.Contains(nextLabel, StringComparison.OrdinalIgnoreCase));

        if (end < 0)
            end = Math.Min(lines.Length, start + 6);

        var block = lines
            .Skip(start)
            .Take(end - start)
            .Where(x =>
                !x.Contains(label, StringComparison.OrdinalIgnoreCase) &&
                !x.Contains("semn", StringComparison.OrdinalIgnoreCase) &&
                !x.Contains("подпись", StringComparison.OrdinalIgnoreCase) &&
                !x.Contains("____________"))
            .ToArray();

        if (block.Length == 0)
        {
            var sameLine = lines[start];
            var afterColon = sameLine.Contains(':')
                ? sameLine[(sameLine.IndexOf(':') + 1)..]
                : sameLine;

            block = [afterColon];
        }

        var text = string.Join(" ", block);
        text = Regex.Replace(text, @"\s+", " ").Trim();
        text = Regex.Replace(text, @"^[:,\s]+", "");

        return text.Length == 0 ? null : text;
    }

    private static string TrimQuotes(string value)
    {
        return value
            .Trim()
            .Trim('„', '“', '”', '"', '«', '»');
    }
}
