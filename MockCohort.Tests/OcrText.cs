using System.Globalization;
using System.Text;

namespace MockCohort.Tests;

public static class OcrText
{
    /// <summary>
    /// Upper case words without diacritics. "I" and "l" look the same in print, and Tesseract
    /// often reads "Ion" as "lon", so they count as one letter here.
    /// </summary>
    public static string Normalize(string text)
    {
        var letters = text
            .Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(NormalizeLetter);
        var words = string.Concat(letters).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }

    /// <summary>
    /// Allows one wrong, missing or extra letter for every ten. A long heading is still
    /// recognisable then, and a short one has to be exact.
    /// </summary>
    public static bool ContainsWithMisreadLetters(string text, string heading)
    {
        // Edit distance, except that the heading may start and end anywhere in the text.
        var previous = new int[text.Length + 1];
        var current = new int[text.Length + 1];
        for (int i = 0; i < heading.Length; i++)
        {
            current[0] = i + 1;
            for (int j = 0; j < text.Length; j++)
            {
                var replaced = previous[j] + (heading[i] == text[j] ? 0 : 1);
                var added = Math.Min(previous[j + 1], current[j]) + 1;
                current[j + 1] = Math.Min(replaced, added);
            }
            (previous, current) = (current, previous);
        }
        return previous.Min() <= heading.Length / 10;
    }

    private static char NormalizeLetter(char c)
    {
        return c switch
        {
            'l' or 'L' or '|' => 'I',
            _ when char.IsLetterOrDigit(c) => char.ToUpperInvariant(c),
            _ => ' ',
        };
    }
}
