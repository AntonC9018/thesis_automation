using System.Text.RegularExpressions;
using System.Diagnostics;
using ScheduleLib.Helper;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace ThesisReview;

public sealed record ThesisTitlePageData
{
    public int PageNumber { get; }
    public string? University { get; }
    public string? Faculty { get; }
    public string? Department { get; }
    // TODO: Change to ScheduleLib.Parsing.Name and make sure it parses
    public string? Author { get; }
    public string? Title { get; }
    public string? Specialty { get; }
    public string? ThesisType { get; }
    public string? DepartmentHead { get; }
    // TODO: Change to ScheduleLib.Parsing.Name and make sure it parses
    public string? ScientificAdvisor { get; }
    public string? Group { get; }
    public int? Year { get; }

    internal ThesisTitlePageData(
        int pageNumber,
        string? university,
        string? faculty,
        string? department,
        string? author,
        string? title,
        string? specialty,
        string? thesisType,
        string? departmentHead,
        string? scientificAdvisor,
        string? group,
        int? year)
    {
        Debug.Assert(pageNumber > 0);

        void NotEmpty(string? s) => Debug.Assert(s != "");
        NotEmpty(university);
        NotEmpty(university);
        NotEmpty(faculty);
        NotEmpty(department);
        NotEmpty(author);
        NotEmpty(title);
        NotEmpty(specialty);
        NotEmpty(thesisType);
        NotEmpty(departmentHead);
        NotEmpty(scientificAdvisor);
        NotEmpty(group);

        PageNumber = pageNumber;
        University = university;
        Faculty = faculty;
        Department = department;
        Author = author;
        Title = title;
        Specialty = specialty;
        ThesisType = thesisType;
        DepartmentHead = departmentHead;
        ScientificAdvisor = scientificAdvisor;
        Group = group;
        Year = year;
    }
}

public readonly record struct TitlePages()
{
    public readonly OneForEachEnumMemberArray<WrittenThesisLanguage, ThesisTitlePageData?> Values = new();
    public ThesisTitlePageData? this[WrittenThesisLanguage lang]
    {
        get => Values[lang];
        set => Values[lang] = value;
    }

    public void Clear()
    {
        Values.Span.Clear();
    }

    public void CopyFrom(TitlePages other)
    {
        other.Values.CopyTo(Values.Span);
    }
}

public static class ThesisTitlePageReader
{
    private static readonly Regex YearRegex =
        new(@"\b(20\d{2})\b", RegexOptions.Compiled);

    private static readonly Regex SpecialtyRegex =
        new(@"^\s*\d{4}\.\d+\s+.+$", RegexOptions.Compiled);

    private static readonly Regex GroupRegex =
        new(@"\b(?:[A-Z]{1,3}\d{4}|[А-ЯA-Z]{1,3}\d{4})\b", RegexOptions.Compiled);

    public static ValueTask<TitlePages> ReadTitlePages(Stream pdfStream)
    {
        if (pdfStream.CanSeek)
            pdfStream.Position = 0;

        using var document = PdfDocument.Open(pdfStream);

        // Only title pages. In these documents: RO title page + RU title page.
        var pagesToRead = Math.Min(2, document.NumberOfPages);
        var result = new TitlePages();

        for (var i = 1; i <= pagesToRead; i++)
        {
            var page = document.GetPage(i);
            var lines = ReadVisualLines(page);

            var t = ParseTitlePage(i, lines);
            if (!t.HasValue)
            {
                continue;
            }

            result[t.Value.Language] = t.Value.Data;
        }

        return new(result);
    }

    private static (WrittenThesisLanguage Language, ThesisTitlePageData Data)? ParseTitlePage(
        int pageNumber,
        string[] lines)
    {
        if (!LooksLikeTitlePage(lines))
        {
            return null;
        }

        var lang = DetectLanguage(lines);

        var university = FirstLineContaining(lines,
            lang == WrittenThesisLanguage.Ru ? "УНИВЕРСИТЕТ" : "UNIVERSITATEA");

        var faculty = FirstLineContaining(lines,
            lang == WrittenThesisLanguage.Ru ? "ФАКУЛЬТЕТ" : "FACULTATEA");

        var department = FirstLineContaining(lines,
            lang == WrittenThesisLanguage.Ru ? "ДЕПАРТАМЕНТ" : "DEPARTAMENT");

        var specialtyIndex = Array.FindIndex(lines, x => SpecialtyRegex.IsMatch(x));
        var specialty = specialtyIndex >= 0 ? lines[specialtyIndex] : null;
        var thesisTypeIndex = FindThesisTypeIndex(lines, lang, specialtyIndex);

        var author = FindAuthor(lines, specialtyIndex);
        var title = FindTitle(lines, author, specialtyIndex, thesisTypeIndex);
        var thesisType = thesisTypeIndex >= 0
            ? lines[thesisTypeIndex]
            : specialtyIndex >= 0 && specialtyIndex + 1 < lines.Length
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

        return (lang, new ThesisTitlePageData(
            pageNumber: pageNumber,
            university: university,
            faculty: faculty,
            department: department,
            author: author,
            title: title,
            specialty: specialty,
            thesisType: thesisType,
            departmentHead: departmentHead,
            scientificAdvisor: advisor,
            group: group,
            year: year
        ));
    }

    private static bool LooksLikeTitlePage(string[] lines)
    {
        var hasInstitutionMarker = lines.Any(x =>
            x.Contains("UNIVERSITATEA", StringComparison.OrdinalIgnoreCase)
            || x.Contains("FACULTATEA", StringComparison.OrdinalIgnoreCase)
            || x.Contains("DEPARTAMENT", StringComparison.OrdinalIgnoreCase)
            || x.Contains("УНИВЕРСИТЕТ", StringComparison.OrdinalIgnoreCase)
            || x.Contains("ФАКУЛЬТЕТ", StringComparison.OrdinalIgnoreCase)
            || x.Contains("ДЕПАРТАМЕНТ", StringComparison.OrdinalIgnoreCase));

        var hasTitlePageBodyMarker = lines.Any(x =>
            SpecialtyRegex.IsMatch(x)
            || x.Contains("Conduc", StringComparison.OrdinalIgnoreCase)
            || x.Contains("Coordonator", StringComparison.OrdinalIgnoreCase)
            || x.Contains("Conducător științific", StringComparison.OrdinalIgnoreCase)
            || x.Contains("Director de departament", StringComparison.OrdinalIgnoreCase)
            || x.Contains("Șef de departament", StringComparison.OrdinalIgnoreCase)
            || x.Contains("Научный руководитель", StringComparison.OrdinalIgnoreCase)
            || x.Contains("руковод", StringComparison.OrdinalIgnoreCase)
            || x.Contains("Директор департамента", StringComparison.OrdinalIgnoreCase));

        return hasInstitutionMarker && hasTitlePageBodyMarker;
    }

    private static string[] ReadVisualLines(Page page)
    {
        var words = page.GetWords()
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .ToArray();
        if (words.Length == 0)
        {
            return NormalizeLines(page.Text);
        }

        var lines = new List<VisualLine>();
        foreach (var word in words.OrderByDescending(x => VerticalCenter(x)).ThenBy(x => x.BoundingBox.Left))
        {
            var center = VerticalCenter(word);
            var tolerance = Math.Max(2.5, word.BoundingBox.Height * 0.35);
            var line = lines.FirstOrDefault(x => Math.Abs(x.VerticalCenter - center) <= tolerance);
            if (line is null)
            {
                line = new(center);
                lines.Add(line);
            }

            line.Words.Add(word);
        }

        return lines
            .OrderByDescending(x => x.VerticalCenter)
            .Select(x => string.Join(' ', x.Words
                .OrderBy(w => w.BoundingBox.Left)
                .Select(w => w.Text)))
            .Select(NormalizeLine)
            .Where(x => x.Length != 0)
            .ToArray();
    }

    private static double VerticalCenter(UglyToad.PdfPig.Content.Word word)
    {
        return (word.BoundingBox.Top + word.BoundingBox.Bottom) / 2;
    }

    private sealed class VisualLine(double verticalCenter)
    {
        public double VerticalCenter { get; } = verticalCenter;
        public List<UglyToad.PdfPig.Content.Word> Words { get; } = [];
    }

    private static string[] NormalizeLines(string text)
    {
        return text
            .Replace('\u00A0', ' ')
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n')
            .Select(NormalizeLine)
            .Where(x => x.Length != 0)
            .ToArray();
    }

    private static string NormalizeLine(string value)
    {
        return Regex.Replace(value.Replace('\u00A0', ' '), @"\s+", " ").Trim();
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
        var departmentIndex = Array.FindIndex(lines, line =>
            line.Contains("DEPARTAMENT", StringComparison.OrdinalIgnoreCase)
            || line.Contains("ДЕПАРТАМЕНТ", StringComparison.OrdinalIgnoreCase));
        if (departmentIndex >= 0)
        {
            var endIndex = specialtyIndex > departmentIndex
                ? specialtyIndex
                : Math.Min(lines.Length, departmentIndex + 8);
            foreach (var line in lines.Skip(departmentIndex + 1).Take(endIndex - departmentIndex - 1))
            {
                var candidate = CleanPersonName(line);
                if (candidate is not null)
                {
                    return candidate;
                }
            }
        }

        var authorLine = FindPersonAfterLabel(
            lines,
            label: DetectLanguage(lines) == WrittenThesisLanguage.Ru ? "Автор" : "Autor",
            nextLabel: DetectLanguage(lines) == WrittenThesisLanguage.Ru ? "КИШИНЕВ" : "Chișinău");
        if (authorLine is not null)
        {
            var candidate = CleanPersonName(authorLine);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        if (specialtyIndex <= 0)
        {
            return null;
        }

        // Author is usually the last short line before the thesis title block.
        for (var i = specialtyIndex - 1; i >= 0; i--)
        {
            var line = CleanPersonName(lines[i]);
            if (line is not null)
            {
                return line;
            }
        }

        return null;
    }

    private static string? FindTitle(
        string[] lines,
        string? author,
        int specialtyIndex,
        int thesisTypeIndex)
    {
        if (author is null)
            return null;

        var authorIndex = Array.FindIndex(lines, x =>
            CleanPersonName(x)?.Equals(author, StringComparison.OrdinalIgnoreCase) == true);

        if (authorIndex < 0)
            return null;

        var titleEndIndex = specialtyIndex > authorIndex
            ? specialtyIndex
            : thesisTypeIndex > authorIndex
                ? thesisTypeIndex
                : Array.FindIndex(lines, authorIndex + 1, IsPersonLabelLine);
        if (titleEndIndex <= authorIndex)
        {
            return null;
        }

        var titleLines = lines
            .Skip(authorIndex + 1)
            .Take(titleEndIndex - authorIndex - 1)
            .Select(TrimQuotes)
            .Where(x => x.Length != 0)
            .ToArray();

        return titleLines.Length == 0
            ? null
            : string.Join(" ", titleLines);
    }

    private static int FindThesisTypeIndex(string[] lines, WrittenThesisLanguage language, int specialtyIndex)
    {
        var start = specialtyIndex >= 0 ? specialtyIndex + 1 : 0;
        for (var i = start; i < lines.Length; i++)
        {
            var line = lines[i];
            if (language == WrittenThesisLanguage.Ro
                && (line.Contains("teză", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("teza", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("lucrarea", StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }

            if (language == WrittenThesisLanguage.Ru
                && (line.Contains("Бакалавр", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("Диплом", StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsPersonLabelLine(string line)
    {
        return line.Contains("Director", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Conducător", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Coordonator", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Autor", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Директор", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Научный", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Автор", StringComparison.OrdinalIgnoreCase);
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

    private static string? CleanPersonName(string value)
    {
        var withoutSignature = Regex.Replace(value, @"_+", " ");
        var beforeGroup = Regex.Replace(
            withoutSignature,
            @"\b(?:gr\.?|grupa|группы|гр\.)\s*[-A-ZА-Я0-9]*\b.*$",
            "",
            RegexOptions.IgnoreCase);
        var beforeComma = beforeGroup.Split(',', StringSplitOptions.TrimEntries)[0];
        var lettersOnly = Regex.Replace(beforeComma, @"[^\p{L}\s'\-]+", " ");
        var words = Regex.Replace(lettersOnly, @"\s+", " ")
            .Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x.Length > 1)
            .Where(x => !IsPersonNameNoiseWord(x))
            .ToArray();

        if (words.Length is < 2 or > 4)
        {
            return null;
        }

        var candidate = string.Join(' ', words);
        return LooksLikePersonName(candidate) ? candidate : null;
    }

    private static bool LooksLikePersonName(string value)
    {
        if (value.Length is < 4 or > 80)
        {
            return false;
        }

        return !ContainsAny(
            value,
            "UNIVERSITATEA",
            "FACULTATEA",
            "DEPARTAMENT",
            "MOLDOVA",
            "ELABORAREA",
            "DEZVOLTAREA",
            "ANALIZA",
            "SISTEM",
            "ALGORITM",
            "COMPLEX",
            "LICEN",
            "TEZ",
            "LUCR",
            "ДЕПАРТАМЕНТ",
            "ФАКУЛЬТЕТ",
            "УНИВЕРСИТЕТ",
            "РАЗРАБОТКА",
            "АНАЛИЗ",
            "РАБОТ");
    }

    private static bool ContainsAny(string text, params string[] values)
    {
        return values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPersonNameNoiseWord(string word)
    {
        return word.Equals("Autor", StringComparison.OrdinalIgnoreCase)
               || word.Equals("Автор", StringComparison.OrdinalIgnoreCase)
               || word.Equals("semnătură", StringComparison.OrdinalIgnoreCase)
               || word.Equals("semnatura", StringComparison.OrdinalIgnoreCase)
               || word.Equals("подпись", StringComparison.OrdinalIgnoreCase)
               || word.Equals("student", StringComparison.OrdinalIgnoreCase)
               || word.Equals("din", StringComparison.OrdinalIgnoreCase)
               || word.Equals("группы", StringComparison.OrdinalIgnoreCase)
               || word.Equals("гр", StringComparison.OrdinalIgnoreCase);
    }
}
