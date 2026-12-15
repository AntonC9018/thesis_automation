using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using Anton.Utilities;
using FmiWebsiteInterop.Api;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using JsonRootObject = FmiWebsiteInterop.Theses.RootObject;
using JsonThesis = FmiWebsiteInterop.Theses.Thesis;
using JsonThesisType = FmiWebsiteInterop.Theses.ThesisType;

namespace ThesisReview;

public static class FmiWebsiteThesesImporter
{
    public static ThesisList ImportFromPath(
        string path,
        ThesisType? thesisType = null,
        INameRemapper? teacherNameRemapper = null,
        INameRemapper? studentNameRemapper = null)
    {
        if (Directory.Exists(path))
        {
            return ImportFromDirectory(
                path,
                thesisType,
                teacherNameRemapper,
                studentNameRemapper);
        }
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Theses JSON source path does not exist: '{path}'.",
                path);
        }

        var extension = Path.GetExtension(path);
        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return ImportFromZip(
                path,
                thesisType,
                teacherNameRemapper,
                studentNameRemapper);
        }
        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            return ImportFromJson(
                stream,
                path,
                thesisType,
                teacherNameRemapper,
                studentNameRemapper);
        }

        throw new NotSupportedException(
            $"Unsupported theses JSON source '{path}'. Expected a directory, .zip archive, or .json file.");
    }

    public static ThesisList ImportFromDirectory(
        string directoryPath,
        ThesisType? thesisType = null,
        INameRemapper? teacherNameRemapper = null,
        INameRemapper? studentNameRemapper = null)
    {
        if (!Directory.Exists(directoryPath))
        {
            throw new DirectoryNotFoundException(
                $"Theses JSON directory does not exist: '{directoryPath}'.");
        }

        var files = Directory
            .EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories)
            .Where(IsJsonPath)
            .OrderBy(x => x, StringComparer.Ordinal);
        var builder = ImmutableArray.CreateBuilder<Thesis>();
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            AddFile(
                builder,
                stream,
                file,
                thesisType,
                teacherNameRemapper,
                studentNameRemapper);
        }
        return new ThesisList
        {
            Items = builder.ToImmutable(),
        };
    }

    public static ThesisList ImportFromZip(
        string zipPath,
        ThesisType? thesisType = null,
        INameRemapper? teacherNameRemapper = null,
        INameRemapper? studentNameRemapper = null)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = archive.Entries
            .Where(x => x.Name.Length > 0 && IsJsonPath(x.Name))
            .OrderBy(x => x.FullName, StringComparer.Ordinal);
        var builder = ImmutableArray.CreateBuilder<Thesis>();
        foreach (var entry in entries)
        {
            using var stream = entry.Open();
            AddFile(
                builder,
                stream,
                $"{zipPath}:{entry.FullName}",
                thesisType,
                teacherNameRemapper,
                studentNameRemapper);
        }
        return new ThesisList
        {
            Items = builder.ToImmutable(),
        };
    }

    private static ThesisList ImportFromJson(
        Stream stream,
        string sourceName,
        ThesisType? thesisType,
        INameRemapper? teacherNameRemapper,
        INameRemapper? studentNameRemapper)
    {
        var builder = ImmutableArray.CreateBuilder<Thesis>();
        AddFile(
            builder,
            stream,
            sourceName,
            thesisType,
            teacherNameRemapper,
            studentNameRemapper);
        return new ThesisList
        {
            Items = builder.ToImmutable(),
        };
    }

    private static void AddFile(
        ImmutableArray<Thesis>.Builder builder,
        Stream stream,
        string sourceName,
        ThesisType? thesisType,
        INameRemapper? teacherNameRemapper,
        INameRemapper? studentNameRemapper)
    {
        var root = JsonSerializer.Deserialize<JsonRootObject>(
                stream,
                ItUsmWebsiteApi.JsonOptions)
            ?? throw new InvalidDataException(
                $"Theses JSON file '{sourceName}' contains null.");
        foreach (var thesis in root.Content)
        {
            if (thesisType is { } target
                && MapThesisType(thesis.ThesisType, sourceName) != target)
            {
                continue;
            }

            builder.Add(ConvertThesis(
                thesis,
                teacherNameRemapper,
                studentNameRemapper));
        }
    }

    private static bool IsJsonPath(string path)
    {
        return Path.GetExtension(path)
            .Equals(".json", StringComparison.OrdinalIgnoreCase);
    }

    private static Thesis ConvertThesis(
        JsonThesis thesis,
        INameRemapper? teacherNameRemapper,
        INameRemapper? studentNameRemapper)
    {
        var studentName = NameHelper.Parse(thesis.StudentName);
        if (studentNameRemapper != null)
        {
            studentName = studentNameRemapper.RemapName(studentName);
        }

        var teacherName = NameHelper.Parse(thesis.Teacher);
        if (teacherNameRemapper != null)
        {
            teacherName = teacherNameRemapper.RemapName(teacherName);
        }

        var thesisNames = new OneForEachEnumMemberArray<ThesisNameLanguage, string?>();
        thesisNames[ThesisNameLanguage.Ro] = thesis.ThesisNameRo;
        thesisNames[ThesisNameLanguage.Ru] = thesis.ThesisNameRu;
        thesisNames[ThesisNameLanguage.En] = thesis.ThesisNameEn;

        return new()
        {
            StudentName = studentName,
            TeacherName = teacherName,
            GroupName = thesis.StudentGroup,
            ThesisNames = thesisNames,
        };
    }

    private static ThesisType MapThesisType(
        JsonThesisType type,
        string sourceName)
    {
        return type.Type switch
        {
            "TEZA_DE_AN" => ThesisType.An,
            "TEZA_DE_LICENTA" => ThesisType.Licenta,
            "TEZA_DE_MASTER" => ThesisType.Master,
            _ => type.TypeId switch
            {
                1 => ThesisType.An,
                2 => ThesisType.Licenta,
                3 => ThesisType.Master,
                _ => throw new InvalidDataException(
                    $"Unknown thesis type '{type.Type}' (id {type.TypeId}) in '{sourceName}'."),
            },
        };
    }
}
