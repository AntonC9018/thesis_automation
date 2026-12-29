using System.Globalization;
using System.Text;

namespace FactsLibTrial.Matching;

public static class TextForm
{
    /// <summary>
    /// The one form of text that is recorded (ADR 0002): "ș" and "ț" with a comma, also where the
    /// source has the old letters with a cedilla.
    /// </summary>
    public static string Clean(string text)
    {
        var letters = text
            .Normalize(NormalizationForm.FormC)
            .Select(c => c switch
            {
                'ş' => 'ș',
                'Ş' => 'Ș',
                'ţ' => 'ț',
                'Ţ' => 'Ț',
                '\u00A0' => ' ',
                _ => c,
            });
        return string.Concat(letters).Trim();
    }

    /// <summary>Upper case without diacritics.</summary>
    public static string ToComparable(string text)
    {
        var letters = text
            .Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        return string.Concat(letters).ToUpperInvariant();
    }

    /// <summary>
    /// The words of <see cref="ToComparable" />. "I" and "l" look the same in print, and Tesseract
    /// often reads "Ion" as "lon", so they count as one letter here.
    /// </summary>
    public static string[] ToWords(string text)
    {
        var letters = ToComparable(text.Replace('l', 'I').Replace('|', 'I'))
            .Select(c => c switch
            {
                'L' => 'I',
                _ when char.IsLetterOrDigit(c) => c,
                _ => ' ',
            });
        return string.Concat(letters).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public static bool IsCyrillic(char c)
    {
        return c is >= '\u0400' and <= '\u052F';
    }

    public static int EditDistance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (int i = 0; i < a.Length; i++)
        {
            current[0] = i + 1;
            for (int j = 0; j < b.Length; j++)
            {
                var replaced = previous[j] + (a[i] == b[j] ? 0 : 1);
                var added = Math.Min(previous[j + 1], current[j]) + 1;
                current[j + 1] = Math.Min(replaced, added);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
