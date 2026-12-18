using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using MockCohort.Plan;

namespace MockCohort.Lists;

public enum WorkbookLayout
{
    /// <summary>A name is in one cell. Used until last year.</summary>
    FullNames,

    /// <summary>Surnames and first names are in separate cells. Used since this year.</summary>
    SplitNames,
}

public static class ThesisWorkbook
{
    private const int TitleRow = 2;
    private const int HeaderRow = 7;

    private readonly record struct Column(
        string Header,
        Func<int, Thesis, string?> GetValue);

    private static readonly Column[] FullNameColumns =
    [
        new("Nr. ord.", (number, _) => $"{number}"),
        new("Grupa academică", (_, x) => x.Student is null ? null : x.Group),
        new("Nume, prenume student", (_, x) => x.Student?.Name),
        new("Numele conducatorului\nștiințific", (_, x) => x.Supervisor.Name),
        new("Tema tezei în română", (_, x) => x.Title.Ro),
        new("Tema tezei în rusă", (_, x) => x.Title.Ru),
        new("Tema tezei în engleză", (_, x) => x.Title.En),
    ];

    private static readonly Column[] SplitNameColumns =
    [
        new("Nr. crt.", (number, _) => $"{number}"),
        new("Anul de studii", (_, x) => GetStudyYear(x.Type)),
        new("Programul de studii", (_, x) => x.Program.NameRo),
        new("Grupa", (_, x) => x.Student is null ? null : x.Group),
        new("Zi / FR", (_, _) => "Zi"),
        new("Nume student", (_, x) => x.Student?.Surname),
        new("Prenume student", (_, x) => x.Student?.FirstName),
        new("Nume conducător", (_, x) => x.Supervisor.Surname),
        new("Prenume conducător", (_, x) => x.Supervisor.FirstName),
        new("Tema tezei · ROMÂNĂ", (_, x) => x.Title.Ro),
        new("Тема работы · РУССКИЙ", (_, x) => x.Title.Ru),
        new("Thesis title · ENGLISH", (_, x) => x.Title.En),
    ];

    public static void Write(
        Stream output,
        WorkbookLayout layout,
        IReadOnlyCollection<Thesis> theses)
    {
        using var workbook = new XLWorkbook();
        foreach (var type in Enum.GetValues<ThesisType>())
        {
            var sheet = workbook.AddWorksheet(GetSheetName(layout, type));
            FillSheet(
                sheet,
                layout == WorkbookLayout.FullNames ? FullNameColumns : SplitNameColumns,
                theses.Where(x => x.Type == type));
        }

        using var saved = new MemoryStream();
        workbook.SaveAs(saved);
        CopyWithoutRandomParts(saved, output);
    }

    private static void FillSheet(
        IXLWorksheet sheet,
        Column[] columns,
        IEnumerable<Thesis> theses)
    {
        sheet.Cell(row: TitleRow, column: 1).Value = "Temele tezelor (date fictive)";
        var title = sheet.Range(
            firstCellRow: TitleRow,
            firstCellColumn: 1,
            lastCellRow: TitleRow,
            lastCellColumn: 5);
        title.Merge();

        for (int i = 0; i < columns.Length; i++)
        {
            GetCell(HeaderRow, i).Value = columns[i].Header;
        }

        var number = 0;
        foreach (var thesis in theses)
        {
            number++;
            for (int i = 0; i < columns.Length; i++)
            {
                GetCell(HeaderRow + number, i).Value = columns[i].GetValue(number, thesis);
            }
        }

        // The real workbooks end with a formatted blank row.
        for (int i = 0; i < columns.Length; i++)
        {
            GetCell(HeaderRow + number + 1, i).Value = Blank.Value;
        }
        return;

        IXLCell GetCell(int row, int columnIndex)
        {
            var cell = sheet.Cell(row: row, column: columnIndex + 1);
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            return cell;
        }
    }

    private static string GetSheetName(WorkbookLayout layout, ThesisType type)
    {
        return (layout, type) switch
        {
            (WorkbookLayout.FullNames, ThesisType.An) => "Teze de an",
            (WorkbookLayout.FullNames, ThesisType.Licenta) => "Teze de licență",
            (WorkbookLayout.FullNames, ThesisType.Master) => "Teze de master",
            (WorkbookLayout.SplitNames, ThesisType.An) => "Proiecte de an",
            (WorkbookLayout.SplitNames, ThesisType.Licenta) => "Licență",
            (WorkbookLayout.SplitNames, ThesisType.Master) => "Master",
            _ => throw new ArgumentOutOfRangeException(nameof(layout)),
        };
    }

    private static string GetStudyYear(ThesisType type)
    {
        return type switch
        {
            ThesisType.An => "2",
            ThesisType.Licenta => "3",
            ThesisType.Master => "2",
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    /// <summary>
    /// A workbook is a ZIP, and each entry has the time it was written. ClosedXML also gives
    /// the optional file with the author and dates a random name, so that file is left out.
    /// </summary>
    private static void CopyWithoutRandomParts(Stream workbook, Stream output)
    {
        const string corePropertiesDirectory = "package/services/metadata/core-properties/";
        const string relationshipsFileName = "_rels/.rels";

        using var source = new ZipArchive(workbook, ZipArchiveMode.Read);
        using var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in source.Entries.OrderBy(x => x.FullName, StringComparer.Ordinal))
        {
            if (entry.FullName.StartsWith(corePropertiesDirectory, StringComparison.Ordinal))
            {
                continue;
            }

            var copy = target.CreateEntry(entry.FullName);
            copy.LastWriteTime = new(year: 1980, month: 1, day: 1, hour: 0, minute: 0, second: 0, TimeSpan.Zero);
            using var from = entry.Open();
            using var to = copy.Open();
            if (entry.FullName == relationshipsFileName)
            {
                CopyRelationships(from, to, corePropertiesDirectory);
            }
            else
            {
                from.CopyTo(to);
            }
        }
    }

    private static void CopyRelationships(Stream from, Stream to, string excludedDirectory)
    {
        var document = XDocument.Load(from);
        var number = 0;
        foreach (var relationship in document.Root!.Elements().ToArray())
        {
            if (relationship.Attribute("Target")!.Value.Contains(excludedDirectory))
            {
                relationship.Remove();
                continue;
            }
            number++;
            relationship.SetAttributeValue("Id", $"root{number}");
        }
        document.Save(to);
    }
}
