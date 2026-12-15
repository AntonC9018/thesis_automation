using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Anton.Utilities;
using Anton.Utilities.Json;
using ScheduleLib.JsonConverters;
using ScheduleLib.Parsing;

namespace ScheduleLib.Application.Core.Topics;

public static class ManifestSerializer
{
    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new SingleValueWrapperConverterFactory());
        options.Converters.Add(new NameJsonConverter());
        options.Converters.Add(new JsonStringEnumConverter<LessonType>());
        options.Converters.Add(new JsonStringEnumConverter<Language>());
        options.Converters.Add(new JsonStringEnumConverter<AttendanceMode>());
        options.Converters.Add(EnumBitArrayJsonHelper.ConverterFactory);

        options.AllowTrailingCommas = true;

        var textEncoder = new TextEncoderSettings();
        textEncoder.AllowRanges(
            UnicodeRanges.BasicLatin,
            UnicodeRanges.Latin1Supplement,
            UnicodeRanges.LatinExtendedA,
            UnicodeRanges.LatinExtendedB,
            UnicodeRanges.LatinExtendedC,
            UnicodeRanges.LatinExtendedD,
            UnicodeRanges.LatinExtendedE);
        options.Encoder = JavaScriptEncoder.Create(textEncoder);
        options.ReferenceHandler = null;
        options.WriteIndented = true;
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.ReadCommentHandling = JsonCommentHandling.Skip;
        return options;
    }

    public static async Task<Manifest> Deserialize(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var options = CreateSerializerOptions();
        var manifest = await JsonSerializer.DeserializeAsync<Manifest>(
            stream,
            options,
            cancellationToken);
        if (manifest is null)
        {
            throw new InvalidDataException("Could not deserialize manifest");
        }
        foreach (var d in manifest.Documents)
        {
            if (d.Semester is { } semester && semester is not (1 or 2))
            {
                throw new InvalidDataException("Topic document semester must be 1 or 2.");
            }

            if (d.Course.IsEmpty)
            {
                throw new InvalidDataException("Expecting the courses to not be empty");
            }
        }
        return manifest;
    }

    public static async Task<Manifest> Serialize(
        Stream stream,
        Manifest manifest,
        CancellationToken cancellationToken)
    {
        var options = CreateSerializerOptions();
        await JsonSerializer.SerializeAsync(
            stream,
            manifest,
            options,
            cancellationToken);
        return manifest;
    }
}

public abstract class TeacherNameManifestException : Exception
{
    public TeacherNameManifestException(string s) : base(s)
    {
    }
}

public sealed class NoTeacherNameException : TeacherNameManifestException
{
    public NoTeacherNameException()
        : base("No teacher name has been found either as a directly provided value or in the manifest")
    {
    }
}

public sealed class UnexpectedTeacherNameException : TeacherNameManifestException
{
    private readonly Name _expected;
    private readonly Name _found;

    public UnexpectedTeacherNameException(Name expected, Name found)
        : base($"Expected name {expected}, got {found}")
    {
        _expected = expected;
        _found = found;
    }
}

public sealed class Manifest
{
    [JsonConstructor]
    internal Manifest()
    {
    }

    public Name? Teacher { get; set; } = null!;
    public string? FileNameWithoutExtension { get; set; }
    public required List<Document> Documents { get; set; }
}

public sealed class Document
{
    [JsonConverter(typeof(SingleValueOrArrayConverter))]
    public List<string>? Groups { get; set; }

    public int? Semester { get; set; }
    public bool WholeGroupOnly { get; set; }
    public string? SubGroup { get; set; }
    public string? Specialization { get; set; }
    public string? Alternative { get; set; }
    public bool AllowMissingLessonTypes { get; set; }
    public required string Path { get; set; }
    public string? Series { get; set; }

    [JsonConverter(typeof(SingleValueOrArrayConverter))]
    public required List<string> Course { get; set; }

    [JsonConverter(typeof(SingleValueOrArrayConverter))]
    public List<Faculty>? Faculty { get; set; }

    public EnumBitArray<AttendanceMode> Attendance { get; set; }
    public LessonType? LessonType { get; set; }
    public Language? Language { get; set; }
    public string? Delimiter { get; set; }

    [JsonConverter(typeof(SingleValueOrArrayConverter))]
    public List<Grade>? Grade { get; set; }
}
