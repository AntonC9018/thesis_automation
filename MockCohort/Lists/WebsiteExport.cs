using System.Globalization;
using System.Text;
using System.Text.Json;
using MockCohort.Plan;

namespace MockCohort.Lists;

/// <summary>
/// The list of theses in the JSON format of the faculty website: one file for each supervisor.
/// </summary>
public static class WebsiteExport
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed record Root(IReadOnlyList<Item> Content);

    private sealed record Item(
        ItemType ThesisType,
        string Teacher,
        string ThesisNameRo,
        string ThesisNameEn,
        string ThesisNameRu,
        string StudentName,
        string StudentGroup);

    private sealed record ItemType(
        int TypeId,
        string Type,
        string Label);

    public readonly record struct SupervisorFile(
        string FileName,
        byte[] Content);

    public static IEnumerable<SupervisorFile> Create(IEnumerable<Thesis> theses)
    {
        return theses
            .GroupBy(x => x.Supervisor)
            .Select(x => new SupervisorFile(
                FileName: $"{CreateSlug(x.Key)}.json",
                Content: JsonSerializer.SerializeToUtf8Bytes(
                    new Root([.. x.SelectMany(CreateItems)]),
                    JsonOptions)));
    }

    /// <summary>The website knows only theses that have a student.</summary>
    private static IEnumerable<Item> CreateItems(Thesis thesis)
    {
        if (thesis.Student is not { } student)
        {
            yield break;
        }
        yield return new(
            ThesisType: GetItemType(thesis.Type),
            Teacher: thesis.Supervisor.Name,
            ThesisNameRo: thesis.Title.Ro,
            ThesisNameEn: thesis.Title.En,
            ThesisNameRu: thesis.Title.Ru,
            StudentName: student.Name,
            StudentGroup: thesis.Group);
    }

    private static ItemType GetItemType(ThesisType type)
    {
        return type switch
        {
            ThesisType.An => new(TypeId: 1, Type: "TEZA_DE_AN", Label: "Teză de an"),
            ThesisType.Licenta => new(TypeId: 2, Type: "TEZA_DE_LICENTA", Label: "Teză de licenta"),
            ThesisType.Master => new(TypeId: 3, Type: "TEZA_DE_MASTER", Label: "Teză de master"),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    private static string CreateSlug(Person person)
    {
        var letters = person.Name
            .Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsLetter(c) ? char.ToLowerInvariant(c) : '-');
        return string.Concat(letters);
    }
}
