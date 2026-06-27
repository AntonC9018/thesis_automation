using System.Buffers;
using System.Text;
using ScheduleLib.Parsing;

public static class PathSegmentSanitizer
{
    private static readonly SearchValues<char> InvalidFileNameChars = CreateInvalidNameChars();
    private static SearchValues<char> CreateInvalidNameChars()
    {
        char[] items = [.. Path.GetInvalidFileNameChars(), '/', '\\', ':'];
        return SearchValues.Create(items);
    }

    public static string Sanitize(Name value)
    {
        var builder = new StringBuilder();
        var lastWasSpace = false;
        foreach (var field in new[]{ NameField.First, NameField.Last })
        {
            foreach (var part in NameHelper.Field(value.Fields, field))
            {
                if (part == null)
                {
                    continue;
                }
                foreach (var c in part)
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
            }
        }

        var sanitized = builder.ToString().Trim().Trim('.');
        return sanitized.Length == 0 ? "unknown" : sanitized;
    }
}
