using System.Linq.Expressions;
using DocumentDatabase;
using ThesisReview;

namespace FactDatabase.Usage;

public readonly record struct ScannedThesisDocumentKey(
    ThesisId Thesis,
    ScannedThesisImageType Type);

public static class BuilderUsage
{
    public static FactHelper<TFact, StudentThesisAssignmentFact>.DependencyBuilder OverridableThesis<TFact>(
        this FactTypeBuilder<TFact> f,
        SelectionDeclaration<ThesisId> thesisAssignment,
        Expression<Func<TFact, OverridableThesisAssignment>> selector)
    {
        Expression<Func<TFact, OptionalFactId<StudentThesisAssignmentFact>> factSelector = default!;
        Expression<Func<TFact, ThesisId>> effectiveThesisSelector = default!;

        var dep = f
            .DependsOn(factSelector);

        dep
            .ConsumesCurrent(thesisAssignment)
            .Matching(effectiveThesisSelector);

        f.ProvidesCurrent(thesisAssignment, effectiveThesisSelector);
        return dep;
    }

    // TODO: Make sure the code that does conversion from expression to sql knows about this function.
    private static ScannedThesisImageType MapDocumentSlot(
        FactAccessor<ScannedImageDataExtractionFact> fact)
    {
        var d = fact.Data;
        return (d.Type, d.DocumentLanguage) switch
        {
            (ThesisDocumentType.Aviz, _) => ScannedThesisImageType.Aviz,
            (ThesisDocumentType.Formular, _) => ScannedThesisImageType.Formular,
            (ThesisDocumentType.Declaration, _) => ScannedThesisImageType.Declaration,
            (ThesisDocumentType.TitlePage, DocumentLanguage.Ru) => ScannedThesisImageType.TitlePageRu,
            (ThesisDocumentType.TitlePage, DocumentLanguage.Ro) => ScannedThesisImageType.TitlePageRo,
            _ => throw new NotSupportedException(),
        };
    }

    public static void Test()
    {
        var builder = new FactTypeCollectionBuilder();

        var scannedImage = builder.DeclareCurrentSelection<DocumentId>();
        var scannedPage = builder.DeclareCurrentSelection<ScannedThesisDocumentKey>();
        var scannedPdf = builder.DeclareCurrentSelection<DocumentId>();
        var thesisPdf = builder.DeclareCurrentSelection<DocumentId>();
        var assignedThesis = builder.DeclareCurrentSelection<ThesisId>();

        var inputDocument = builder.Fact<InputDocumentFact>(f =>
        {
            f.NaturalKey(x => x.DocumentId);

            f.ProvidesCurrentWithNaturalKey(scannedImage);
            f.ProvidesCurrentWithNaturalKey(thesisPdf);
        });
        _ = inputDocument;


        builder.Fact<ScannedImageDataExtractionFact>(f =>
        {
            f.NaturalKey(x => x.Image);
            f.DependsOn(x => x.SourceImageFact)
                .InvalidatedWhenAnyFieldChanges()
                .ConsumesCurrent(scannedImage)
                .MatchingOwnNaturalKey();
        });
        builder.Fact<ScannedImageThesisAssignmentFact>(f =>
        {
            f.NaturalKey(x => x.Image);

            f.DependsOn(x => x.ImageData)
                .InvalidatedWhenAnyOfTheseChange(x => new 
                {
                    x.StudentName, 
                    x.ThesisTitle,
                })
                .ConsumesCurrent(scannedImage)
                .Matching(x => x.Image);

            f.ProvidesCurrent(scannedPage, (x, db) => new(
                x.Thesis.EffectiveThesisId,
                // Functions need to get registered somehow.
                // And have their mapping duplicated in SQL if this is going to be used.
                // Holy this is such a headache.
                // I HAVE to look for alternatives, this is not sustainable.
                MapDocumentSlot(db.Get(x.ImageData))));

            f.DependsOn(x => x.Thesis.Fact)
                .InvalidatedWhenAnyFieldChanges()
                .ConsumesCurrent(assignedThesis)
                .Matching(x => x.Thesis.EffectiveThesisId);
        });

        builder.Fact<ThesisPdfDataExtractionFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);

            f.DependsOn(x => x.SourcePdfFact)
                .InvalidatedWhenAnyOfTheseChange(x => x.Version)
                .ConsumesCurrent(thesisPdf)
                .Matching(x => x.Pdf);
        });

        builder.Fact<ThesisPdfThesisAssignmentFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);

            f.DependsOn(x => x.ThesisPdfData)
                .InvalidatedWhenAnyOfTheseChange(x => new
                {
                    x.TitlePages,
                })
                .ConsumesCurrent(thesisPdf)
                .MatchingOwnNaturalKey();

            f.OverridableThesis(assignedThesis, x => x.Thesis);
        });

        builder.Fact<CompletePackageFact>(f =>
        {
            f.NaturalKey(x => x.ThesisAssignment.EffectiveThesisId);

            f.DependsOnEach(x => x.ScannedPages, item => item.AssignmentFact)
                .RecreateWhenAnyOfTheseChange(x => x.Image)
                .SelectLatest(scannedPage)
                .Matching(c => new(c.Fact.ThesisAssignment.EffectiveThesisId, c.Index));

            f.DependsOn(x => x.ThesisPdf.AssignmentFact)
                .InvalidatedWhenAnyOfTheseChange(x => x.Pdf)
                // This code is duplicated, we want a helper here.
                .ConsumesCurrent(assignedThesis)
                .Matching(x => x.ThesisAssignment.EffectiveThesisId);

            // Strictly speaking, this just needs document recreation.
            f.OverridableThesis(assignedThesis, x => x.ThesisAssignment);
        });

        builder.Fact<PdfSplitExecutionFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);
            f.DependsOn(x => x.SourceFact)
                .InvalidatedWhenAnyFieldChanges()
                .ConsumesCurrent(thesisPdf)
                .MatchingOwnNaturalKey();
        });

        // This one needs more thought. It's not clear how this is going to be invalidated.
        // We have no way of checking, so invalidate always?
        builder.Fact<SplitImageFact>(f =>
        {
            f.NaturalKey((x, db) => new
            {
                x.PageNumber,
                db.Get(x.Execution).Data.Pdf,
            });

            f.DependsOn(x => x.Execution)
                .InvalidatedAlways()
                .ConsumesCurrent(scannedPdf)
                .Matching((x, db) => db.Get(x.Execution).Data.Pdf);

            f.ProvidesCurrent(scannedImage, x => x.OutputImage);
        });

        builder.Fact<PdfSplitExecutionFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);
            f.DependsOn(x => x.SourceFact)
                .InvalidatedWhenAnyOfTheseChange(x => x.Version)
                .ConsumesCurrent(scannedPdf);
        });

        builder.Fact<StudentThesisImportBatchFact>(f =>
        {
            f.NaturalKey(x => x.ImportedHash);
        });

        builder.Fact<StudentThesisAssignmentFact>(f =>
        {
            f.NaturalKey(x => x.Thesis);

            // This should be the default
            f.DependsOn(x => x.SourceId)
                .InvalidatedAlways();

            f.ProvidesCurrent(assignedThesis, x => x.Thesis);
        });
    }
}

