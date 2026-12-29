using System.Text.RegularExpressions;
using FactsLibTrial.Matching;
using FactsLibTrial.Pipeline;

namespace FactsLibTrial.Pages;

public readonly record struct ReadContent(FormKind Kind, string? Name);

public static partial class PageReader
{
    private readonly record struct FormMark(FormKind Kind, string Text);

    // Each form has several, since OCR can misread a letter in any of them.
    private static readonly FormMark[] FormMarks =
    [
        new(FormKind.Declaration, "DECLARATIE PRIVIND CONTRIBUTIA"),
        new(FormKind.Declaration, "SUBSEMNATUL"),
        new(FormKind.Declaration, "DECLAR PE PROPRIA RASPUNDERE"),
        new(FormKind.Formular, "FORMULAR DE EVALUARE"),
        new(FormKind.Formular, "VERIFICAREA ANTIPLAGIAT"),
        new(FormKind.Formular, "RAPORTUL DE SIMILITUDINE"),
        new(FormKind.Aviz, "AVIZ LA TEZA"),
        new(FormKind.Aviz, "ELABORATA DE STUDENTUL"),
        new(FormKind.Aviz, "NOTA PROPUSA"),
        new(FormKind.Aviz, "ОТЗЫВ РУКОВОДИТЕЛЯ"),
        new(FormKind.Aviz, "РАЗРАБОТАННОИ СТУДЕНТОМ"),
        new(FormKind.Aviz, "ПРЕДЛАГАЕМАЯ ОЦЕНКА"),
        new(FormKind.TitlePageRo, "UNIVERSITATEA DE STAT"),
        new(FormKind.TitlePageRo, "FACULTATEA DE MATEMATICA"),
        new(FormKind.TitlePageRo, "DEPARTAMENTUL INFORMATICA"),
        new(FormKind.TitlePageRu, "ГОСУДАРСТВЕННЫИ УНИВЕРСИТЕТ"),
        new(FormKind.TitlePageRu, "ФАКУЛЬТЕТ МАТЕМАТИКИ"),
        new(FormKind.TitlePageRu, "ДЕПАРТАМЕНТ ИНФОРМАТИКИ"),
    ];

    public static ReadContent Read(string textRo, string textRu)
    {
        var letterCount = textRu.Count(char.IsLetter);
        var isRussian = 2 * textRu.Count(TextForm.IsCyrillic) > letterCount;
        return Read(isRussian ? textRu : textRo);
    }

    public static ReadContent Read(string text)
    {
        var lines = TextForm.Clean(text)
            .Split('\n')
            .Select(x => WhitespaceRegex.Replace(x, " ").Trim())
            .Where(x => x.Length != 0)
            .ToArray();
        var kind = FindKind(string.Join(' ', lines));
        var name = kind switch
        {
            FormKind.None => null,
            FormKind.TitlePageRo or FormKind.TitlePageRu => FindUnderDepartment(lines),
            FormKind.Aviz => FindAfter(lines, AvizNameRegex),
            FormKind.Formular => FindAfter(lines, FormularNameRegex),
            FormKind.Declaration => FindAfter(lines, DeclarationNameRegex),
            _ => throw new InvalidOperationException($"Unexpected kind {kind}."),
        };
        return new(Kind: kind, Name: CleanName(name));
    }

    private static FormKind FindKind(string text)
    {
        var upper = TextForm.ToComparable(text);
        return FormMarks
            .FirstOrDefault(x => upper.Contains(x.Text, StringComparison.Ordinal))
            .Kind;
    }

    private static string? FindUnderDepartment(string[] lines)
    {
        var department = Array.FindIndex(lines, DepartmentRegex.IsMatch);
        return department == -1 ? null : lines.ElementAtOrDefault(department + 1);
    }

    private static string? FindAfter(string[] lines, Regex label)
    {
        return lines
            .Select(x => label.Match(x))
            .FirstOrDefault(x => x.Success)
            ?.Groups["value"].Value;
    }

    private static string? CleanName(string? name)
    {
        if (name is null)
        {
            return null;
        }
        var words = NotNameRegex.Replace(name, " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x.Length > 1)
            .ToArray();
        return words.Length < 2 ? null : string.Join(' ', words);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex { get; }

    [GeneratedRegex(@"[^\p{L}'\-]+")]
    private static partial Regex NotNameRegex { get; }

    [GeneratedRegex(@"^(DEPARTAMENTUL|ДЕПАРТАМЕНТ)\b")]
    private static partial Regex DepartmentRegex { get; }

    [GeneratedRegex(@"(studentul|студентом)\s*:?\s*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex AvizNameRegex { get; }

    [GeneratedRegex(@"Autorul tezei\S*\s*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex FormularNameRegex { get; }

    [GeneratedRegex(@"Subsemnat\w*(\(\w*\))?\s*(?<value>.*?),?\s*autor\b", RegexOptions.IgnoreCase)]
    private static partial Regex DeclarationNameRegex { get; }
}
