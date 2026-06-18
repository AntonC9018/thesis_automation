using DocumentDatabase;
using ThesisReview.Common;

public sealed class DocumentDatabaseTests
{
    [Fact]
    public void UniquePathDocumentDbUsesBasePathAndFilePathAsDocumentKey()
    {
        var db = new UniquePathDocumentDb(new());
        var basePath1 = db.EnsureBasePath(new()
        {
            BasePath = new(Path.GetFullPath("/tmp/base-one")),
            Tag = BasePathTag.ScannedPdf,
        }).Id;
        var basePath2 = db.EnsureBasePath(new()
        {
            BasePath = new(Path.GetFullPath("/tmp/base-two")),
            Tag = BasePathTag.ScannedPdf,
        }).Id;

        var doc1 = db.GetOrAddDocument(new()
        {
            BasePath = basePath1,
            FilePath = new("same.pdf"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Pdf,
        });
        var doc2 = db.GetOrAddDocument(new()
        {
            BasePath = basePath2,
            FilePath = new("same.pdf"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Pdf,
        });

        Assert.NotEqual(doc1.Id, doc2.Id);
    }

    [Fact]
    public void UniquePathDocumentDbReusesSameBasePathAndFilePath()
    {
        var db = new UniquePathDocumentDb(new());
        var basePath = db.EnsureBasePath(new()
        {
            BasePath = new(Path.GetFullPath("/tmp/base-one")),
            Tag = BasePathTag.ScannedPdf,
        }).Id;

        var doc1 = db.GetOrAddDocument(new()
        {
            BasePath = basePath,
            FilePath = new("same.pdf"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Pdf,
        });
        var doc2 = db.GetOrAddDocument(new()
        {
            BasePath = basePath,
            FilePath = new("same.pdf"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Pdf,
        });

        Assert.Equal(doc1.Id, doc2.Id);
    }

    [Fact]
    public void RelatedDocumentsGetGroupReturnsBackingGroup()
    {
        var db = new UniquePathDocumentDb(new());
        var doc1 = db.GetOrAddDocument(new()
        {
            FilePath = new("1.pdf"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Pdf,
        }).Id;
        var doc2 = db.GetOrAddDocument(new()
        {
            FilePath = new("2.png"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Png,
        }).Id;
        var relatedDocuments = new RelatedDocuments(db);

        relatedDocuments.Add(doc1, doc2);

        var group = relatedDocuments.GetGroup(doc1);

        Assert.Contains(doc1, relatedDocuments.GetGroup(doc2));
        Assert.Contains(doc2, relatedDocuments.GetGroup(doc1));
        Assert.Same(group, relatedDocuments.GetGroup(doc2));
    }

    [Fact]
    public void RelatedDocumentsGetGroupCreatesSingletonGroup()
    {
        var db = new UniquePathDocumentDb(new());
        var doc = db.GetOrAddDocument(new()
        {
            FilePath = new("1.pdf"),
            DocumentFormat = DocumentDatabase.DocumentFormat.Pdf,
        }).Id;
        var relatedDocuments = new RelatedDocuments(db);

        var group = relatedDocuments.GetGroup(doc);

        Assert.Equal([doc], group);
        Assert.Same(group, relatedDocuments.GetGroup(doc));
    }

    [Fact]
    public void RelatedPathsStoresDirectBasePathRelationsOnly()
    {
        var a = new BasePathId(0);
        var b = new BasePathId(1);
        var c = new BasePathId(2);
        var relatedPaths = new RelatedPaths();

        relatedPaths.Add(a: a, b: b);
        relatedPaths.Add(a: a, b: c);

        Assert.Equal([a, b, c], relatedPaths.GetGroup(a).OrderBy(x => x.Value));
        Assert.Equal([a, b], relatedPaths.GetGroup(b).OrderBy(x => x.Value));
        Assert.Equal([a, c], relatedPaths.GetGroup(c).OrderBy(x => x.Value));
        Assert.NotSame(relatedPaths.GetGroup(b), relatedPaths.GetGroup(c));
        Assert.Equal(a, relatedPaths.GetRelation(b));
        Assert.Equal(a, relatedPaths.GetRelation(c));
    }
}
