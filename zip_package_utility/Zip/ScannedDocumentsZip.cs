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
    public List<ThesisTitlePageData> OriginalTitlePages { get; } = [];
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
            foreach (var tpage in OriginalTitlePages)
            {
                Debug.Assert(tpage.Author != "");
                Debug.Assert(tpage.Title != "");
            }
            foreach (var tpage in OriginalTitlePages)
            {
                if (tpage.Language != WrittenThesisLanguage.Ru)
                {
                    continue;
                }
                if (tpage.Author != null && tpage.Title != null)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public void AddAliasesFromTitlePages(IEnumerable<ThesisTitlePageData> titlePages)
    {
        foreach (var page in titlePages)
        {
            if (string.IsNullOrWhiteSpace(page.Author))
            {
                continue;
            }

            var target = NameNormalizer.ContainsCyrillic(page.Author)
                ? CyrillicAliases
                : LatinAliases;
            if (!target.Any(x => IgnoreDiacriticsAndCaseComparer.Instance.Equals(x, page.Author)))
            {
                target.Add(page.Author);
            }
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

