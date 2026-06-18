using System.Buffers;
using System.Text;

public static class PathSegmentSanitizer
{
    private static readonly SearchValues<char> InvalidFileNameChars = CreateInvalidNameChars();
    private static SearchValues<char> CreateInvalidNameChars()
    {
        char[] items = [.. Path.GetInvalidFileNameChars(), '/', '\\', ':'];
        return SearchValues.Create(items);
    }

    public static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);
        var lastWasSpace = false;
        foreach (var c in value)
        {
            var next = InvalidFileNameChars.Contains(c) ? '_' : c;
            if (char.IsWhiteSpace(next))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                }
                lastWasSpace = true;
                continue;
            }

            builder.Append(next);
            lastWasSpace = false;
        }

        var sanitized = builder.ToString().Trim().Trim('.');
        return sanitized.Length == 0 ? "unknown" : sanitized;
    }
}
