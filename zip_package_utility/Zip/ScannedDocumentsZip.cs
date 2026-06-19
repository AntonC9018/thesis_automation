using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib;
using ScheduleLib.Helper;
using ScheduleLib.Theses.Parsing;

namespace ThesisReview;

public enum ScannedThesisDocumentType
{
    TitlePageRo,
    TitlePageRu,
    Declaration,
    Aviz,
    Formular,
}

public sealed class ScannedThesisDocumentsZipState
{
    public ScannedThesisDocumentsZipState(Thesis thesis)
    {
        Thesis = thesis;
        LatinAliases.Add(StudentDisplayName);
    }

    public Thesis Thesis { get; }
    public OptionalDocumentId OriginalThesisPdfId { get; set; } = OptionalDocumentId.Null;
    public TitlePages OriginalTitlePages { get; } = new();
    public List<string> LatinAliases { get; } = [];
    public List<string> CyrillicAliases { get; } = [];
    public OneForEachEnumMemberArray<ScannedThesisDocumentType, List<ClassifiedPageInfo>> Buckets { get; } =
        CreateBuckets();

    public string StudentDisplayName => Thesis.StudentName.ToString();
    public string TeacherDisplayName => Thesis.TeacherName.ToString();

    public bool HasRussianOriginalTitlePage
    {
        get
        {
            if (CyrillicAliases.Count > 0)
            {
                return true;
            }
            var russianPage = OriginalTitlePages[WrittenThesisLanguage.Ru];
            return russianPage != null;
        }
    }

    public void AddAliasesFromTitlePages(TitlePages titlePages)
    {
        AddAliasFromTitlePage(titlePages[WrittenThesisLanguage.Ro]);
        AddAliasFromTitlePage(titlePages[WrittenThesisLanguage.Ru]);
    }

    private void AddAliasFromTitlePage(ThesisTitlePageData? page)
    {
        if (page?.Author == null)
        {
            return;
        }

        var target = NameNormalizer.ContainsCyrillic(page.Author)
            ? CyrillicAliases
            : LatinAliases;
        if (!target.Any(x => IgnoreDiacriticsAndCaseComparer.Instance.Equals(x, page.Author)))
        {
            target.Add(page.Author);
        }
    }

    public IReadOnlyList<ClassifiedPageInfo> GetPages(ScannedThesisDocumentType bucket)
    {
        return Buckets[bucket]
            .OrderBy(x => x.ImageId.Value)
            .ToArray();
    }

    public IEnumerable<DocumentId> GetAllPackageImageIds()
    {
        foreach (var bucket in Buckets)
        {
            foreach (var page in bucket.Value)
            {
                yield return page.ImageId;
            }
        }
    }

    private static OneForEachEnumMemberArray<ScannedThesisDocumentType, List<ClassifiedPageInfo>> CreateBuckets()
    {
        var buckets = OneForEach.Enum<ScannedThesisDocumentType>().CreateArray<List<ClassifiedPageInfo>>();
        foreach (var b in buckets)
        {
            b.Value = [];
        }
        return buckets;
    }
}
