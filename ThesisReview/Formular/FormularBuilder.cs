using UniversityModels;
using ScheduleLib.Helper;

namespace Aviz;

public sealed class FormularBuilder(FormularBuilderModel model) : IValidate
{
    public static FormularBuilder Create(ThesisInfoBuilder thesis)
    {
        return new FormularBuilder(new(thesis.Model));
    }

    public FormularBuilderModel Model { get; } = model;

    public void Validate(ref ValidationHelper h)
    {
        var m = Model;
        _ = m;
        h.MissingCheck(m.OriginalityReport.CitCoefficient.FinalValue);
        h.MissingCheck(m.OriginalityReport.CitCoefficient.InitialValue);
        h.MissingCheck(m.OriginalityReport.SimilarityCoefficient1.FinalValue);
        h.MissingCheck(m.OriginalityReport.SimilarityCoefficient1.InitialValue);

        var tw = m.OriginalityReport.TechnicalWarnings;
        foreach (var x in tw)
        {
            if (x.Value == -1)
            {
                h.AddMissing($"OriginalityReport.TechnicalWarnings[{x.Value}]");
            }
        }
    }
}

public sealed class FormularBuilderModel(ThesisInfoBuilderModel thesis)
{
    public ThesisInfoBuilderModel Thesis { get; } = thesis;
    public Language Language => Language.Ro;
    public EnumBitArray<OriginalityReviewMode> ReviewModes { get; set; } = new();
    public OriginalityResolution OriginalityResolution { get; set; } = OriginalityResolution.Unspecified;
    public OriginalityReportBuilderModel OriginalityReport { get; } = new();
}

public sealed class OriginalityReportBuilderModel
{
    public DateOnly? ReportDate { get; set; }
    public string? InternalRegistrationNumber { get; set; }
    public string? DocumentId { get; set; }
    public SimilarityCoefficientBuilderModel SimilarityCoefficient1 { get; } = new();
    public SimilarityCoefficientBuilderModel SimilarityCoefficient2 { get; } = new();
    public SimilarityCoefficientBuilderModel CitCoefficient { get; } = new();
    public OneForEachEnumMemberArray<TechnicalWarningType, int> TechnicalWarnings { get; } = CreateWarnings();

    private static OneForEachEnumMemberArray<TechnicalWarningType, int> CreateWarnings()
    {
        var ret = OneForEach.Enum<TechnicalWarningType>().CreateArray<int>();
        Array.Fill(ret.Storage, -1);
        return ret;
    }
}

public enum TechnicalWarningType
{
    ForeignAlphabetCharacters,
    Extensions,
    MicroSpaces,
    WhiteCharacters,
    Other,
}

public sealed class SimilarityCoefficientBuilderModel
{
    public string? InitialValue { get; set; }
    public string? FinalValue { get; set; }
}

public enum OriginalityReviewMode
{
    IndividualAnalysis,
    CollegialReview,
}

public enum OriginalityResolution
{
    Unspecified = -1,
    Acceptable,
    RemediationRequired,
    DeepReviewRequired,
    RejectOrEthics,
}

public static class FormularBuilderExtensions
{
    extension(FormularBuilder builder)
    {
        public void ReviewMode(OriginalityReviewMode reviewMode)
        {
            var reviewModes = builder.Model.ReviewModes;
            reviewModes.Set(reviewMode);
            builder.Model.ReviewModes = reviewModes;
        }

        public void ReviewModes(EnumBitArray<OriginalityReviewMode> reviewModes)
        {
            builder.Model.ReviewModes = reviewModes;
        }

        public void ReviewModes(params ReadOnlySpan<OriginalityReviewMode> reviewModes)
        {
            builder.Model.ReviewModes = EnumBitArray<OriginalityReviewMode>.From(reviewModes);
        }

        public void OriginalityResolution(OriginalityResolution resolution)
        {
            builder.Model.OriginalityResolution = resolution;
        }

        public void ReportDate(DateOnly reportDate)
        {
            builder.Model.OriginalityReport.ReportDate = reportDate;
        }

        public void InternalRegistrationNumber(string internalRegistrationNumber)
        {
            builder.Model.OriginalityReport.InternalRegistrationNumber = internalRegistrationNumber;
        }

        public void ReportDocumentId(string documentId)
        {
            builder.Model.OriginalityReport.DocumentId = documentId;
        }

        public void SimilarityCoefficient1<TState>(TState state, Action<TState, SimilarityCoefficientBuilderModel> configure)
        {
            configure(state, builder.Model.OriginalityReport.SimilarityCoefficient1);
        }

        public void SimilarityCoefficient1(Action<SimilarityCoefficientBuilderModel> configure)
        {
            builder.SimilarityCoefficient1(0, (x, model) =>
            {
                _ = x;
                configure(model);
            });
        }

        public void SimilarityCoefficient2<TState>(TState state, Action<TState, SimilarityCoefficientBuilderModel> configure)
        {
            configure(state, builder.Model.OriginalityReport.SimilarityCoefficient2);
        }

        public void SimilarityCoefficient2(Action<SimilarityCoefficientBuilderModel> configure)
        {
            builder.SimilarityCoefficient2(0, (x, model) =>
            {
                _ = x;
                configure(model);
            });
        }

        public void CitCoefficient<TState>(TState state, Action<TState, SimilarityCoefficientBuilderModel> configure)
        {
            configure(state, builder.Model.OriginalityReport.CitCoefficient);
        }

        public void CitCoefficient(Action<SimilarityCoefficientBuilderModel> configure)
        {
            builder.CitCoefficient(0, (x, model) =>
            {
                _ = x;
                configure(model);
            });
        }

        public void TechnicalWarnings<TState>(TState state, Action<TState, OneForEachEnumMemberSpan<TechnicalWarningType, int>> configure)
        {
            configure(state, builder.Model.OriginalityReport.TechnicalWarnings.Span);
        }

        public void TechnicalWarnings(Action<OneForEachEnumMemberSpan<TechnicalWarningType, int>> configure)
        {
            builder.TechnicalWarnings(0, (x, model) =>
            {
                _ = x;
                configure(model);
            });
        }
    }
}
