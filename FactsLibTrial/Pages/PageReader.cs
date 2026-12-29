using System.Text.RegularExpressions;
using FactsLibTrial.Matching;
using FactsLibTrial.Pipeline;

namespace FactsLibTrial.Pages;

public readonly record struct ReadContent(FormKind Kind, string? Name);

/// <summary>
/// Finds out which form a text is from and whose it is. The phrases and scores are those of the old
/// code, for the forms that the mock cohort has.
/// </summary>
public static partial class PageReader
{
    private const int MinScore = 50;

    private readonly record struct Phrase(FormKind Kind, int Score, string Text);

    private static readonly Phrase[] Phrases =
    [
        new(FormKind.Declaration, Score: 55, "DECLARATIE PRIVIND CONTRIBUTIA"),
        new(FormKind.Declaration, Score: 30, "UTILIZAREA INSTRUMENTELOR DE INTELIGEN"),
        new(FormKind.Declaration, Score: 25, "SUBSEMNAT"),
        new(FormKind.Declaration, Score: 15, "DECLAR PE PROPRIA"),
        new(FormKind.Formular, Score: 55, "FORMULAR DE EVALUARE A ORIGINALIT"),
        new(FormKind.Formular, Score: 45, "VERIFICAREA ANTIPLAGIAT"),
        new(FormKind.Formular, Score: 35, "INDICATORII DIN RAPORTUL DE SIMILITUDINE"),
        new(FormKind.Formular, Score: 20, "AUTORUL TEZEI"),
        new(FormKind.Aviz, Score: 50, "AVIZ"),
        new(FormKind.Aviz, Score: 50, "ОТЗЫВ РУКОВОДИТЕЛЯ"),
        new(FormKind.Aviz, Score: 25, "STUDENT"),
        new(FormKind.Aviz, Score: 25, "СТУДЕНТ"),
        new(FormKind.TitlePageRo, Score: 25, "UNIVERSITATEA DE STAT"),
        new(FormKind.TitlePageRo, Score: 20, "FACULTATEA DE MATEMATIC"),
        new(FormKind.TitlePageRo, Score: 15, "DEPARTAMENT"),
        new(FormKind.TitlePageRo, Score: 15, "LICENT"),
        new(FormKind.TitlePageRo, Score: 15, "MASTER"),
        new(FormKind.TitlePageRu, Score: 25, "ГОСУДАРСТВЕННЫИ УНИВЕРСИТЕТ"),
        new(FormKind.TitlePageRu, Score: 20, "ФАКУЛЬТЕТ МАТЕМАТИКИ"),
        new(FormKind.TitlePageRu, Score: 15, "ДЕПАРТАМЕНТ"),
        new(FormKind.TitlePageRu, Score: 15, "РАБОТА"),
    ];

    /// <param name="textRo">What the model for Romanian reads.</param>
    /// <param name="textRu">What the model for Russian reads.</param>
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
            FormKind.TitlePageRo or FormKind.TitlePageRu => ReadTitlePage(lines),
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
        var best = Phrases
            .Where(x => upper.Contains(x.Text, StringComparison.Ordinal))
            .GroupBy(x => x.Kind)
            .Select(x => (Kind: x.Key, Score: x.Sum(y => y.Score)))
            .DefaultIfEmpty()
            .MaxBy(x => x.Score);
        return best.Score >= MinScore ? best.Kind : FormKind.None;
    }

    /// <summary>The name is under the department.</summary>
    private static string? ReadTitlePage(string[] lines)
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
