using System.IO.Compression;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;

public sealed class FmiWebsiteThesesImporterTests
{
    private static string FixtureDirectory => Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "FmiWebsiteTheses");

    [Fact]
    public void ImportFromDirectoryReadsAllThesesAndBuildsDomain()
    {
        var list = FmiWebsiteThesesImporter.ImportFromPath(FixtureDirectory);
        Assert.Equal(4, list.Items.Length);

        var domain = ThesisWorkbookDomain.Create(list.Items);
        Assert.Equal(2, domain.Teachers.Count);
        Assert.Equal(4, domain.Students.Count);
        Assert.Equal(4, domain.Theses.Count);

        var theses = domain.Theses.Ids
            .Select(id => domain.Theses[id])
            .ToArray();
        var russianOnly = Assert.Single(theses, x => x.GroupName == "RU-101");
        Assert.Equal("Elev Patru", domain.Students[russianOnly.StudentId].Name.ToString());
        Assert.Equal("Proba Sergiu", domain.Teachers[russianOnly.TeacherId].DisplayName);
        Assert.Equal(
            "Вымышленная работа для русской группы",
            russianOnly.ThesisNames[ThesisNameLanguage.Ru]);
        Assert.Null(russianOnly.ThesisNames[ThesisNameLanguage.Ro]);
        Assert.Null(russianOnly.ThesisNames[ThesisNameLanguage.En]);
    }

    [Fact]
    public void ImportFiltersByThesisType()
    {
        var licenta = FmiWebsiteThesesImporter.ImportFromDirectory(
            FixtureDirectory,
            thesisType: ThesisType.Licenta);
        Assert.Equal(3, licenta.Items.Length);
        Assert.DoesNotContain(
            licenta.Items,
            x => x.StudentName.ToString() == "Elev Trei");

        var master = FmiWebsiteThesesImporter.ImportFromDirectory(
            FixtureDirectory,
            thesisType: ThesisType.Master);
        var thesis = Assert.Single(master.Items);
        Assert.Equal("Elev Trei", thesis.StudentName.ToString());
    }

    [Fact]
    public void ImportFromZipMatchesDirectoryImport()
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"factslib-theses-json-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var zipPath = Path.Combine(tempDirectory, "theses-export.zip");
            ZipFile.CreateFromDirectory(FixtureDirectory, zipPath);

            var fromDirectory = FmiWebsiteThesesImporter.ImportFromPath(
                FixtureDirectory,
                ThesisType.Licenta);
            var fromZip = FmiWebsiteThesesImporter.ImportFromPath(
                zipPath,
                ThesisType.Licenta);

            Assert.Equal(fromDirectory.Items.Length, fromZip.Items.Length);
            Assert.Equal(
                fromDirectory.Items.Select(Describe),
                fromZip.Items.Select(Describe));
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void ImportAppliesNameRemappers()
    {
        var result = FmiWebsiteThesesImporter.ImportFromDirectory(
            FixtureDirectory,
            thesisType: ThesisType.Master,
            teacherNameRemapper: new RenameRemapper("Proba Sergiu", "Remapped Teacher"),
            studentNameRemapper: new RenameRemapper("Elev Trei", "Remapped Student"));
        var thesis = Assert.Single(result.Items);
        Assert.Equal("Remapped Student", thesis.StudentName.ToString());
        Assert.Equal("Remapped Teacher", thesis.TeacherName.ToString());
    }

    private static string Describe(ScheduleLib.Theses.Parsing.Thesis thesis)
    {
        return $"{thesis.StudentName}|{thesis.TeacherName}|{thesis.GroupName}|{thesis.ThesisNames[ThesisNameLanguage.Ro] ?? ""}|{thesis.ThesisNames[ThesisNameLanguage.Ru] ?? ""}|{thesis.ThesisNames[ThesisNameLanguage.En] ?? ""}";
    }

    private sealed class RenameRemapper(string from, string to) : INameRemapper
    {
        public Name RemapName(Name name)
        {
            return name.ToString() == from
                ? NameHelper.Parse(to)
                : name;
        }
    }
}
