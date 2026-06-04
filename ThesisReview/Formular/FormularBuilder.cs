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
    public TechnicalWarningsBuilderModel TechnicalWarnings { get; } = new();
}

public sealed class SimilarityCoefficientBuilderModel
{
    public string? InitialValue { get; set; }
    public string? FinalValue { get; set; }
}

public sealed class TechnicalWarningsBuilderModel
{
    public int? ForeignAlphabetCharacters { get; set; }
    public int? Extensions { get; set; }
    public int? MicroSpaces { get; set; }
    public int? WhiteCharacters { get; set; }
    public int? Other { get; set; }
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

        public void SimilarityCoefficient1(string initialValue, string? finalValue = null)
        {
            SetCoefficient(
                builder.Model.OriginalityReport.SimilarityCoefficient1,
                initialValue,
                finalValue);
        }

        public void SimilarityCoefficient2(string initialValue, string? finalValue = null)
        {
            SetCoefficient(
                builder.Model.OriginalityReport.SimilarityCoefficient2,
                initialValue,
                finalValue);
        }

        public void CitCoefficient(string initialValue, string? finalValue = null)
        {
            SetCoefficient(
                builder.Model.OriginalityReport.CitCoefficient,
                initialValue,
                finalValue);
        }

        public void TechnicalWarnings(
            int foreignAlphabetCharacters,
            int extensions,
            int microSpaces,
            int whiteCharacters,
            int other)
        {
            var warnings = builder.Model.OriginalityReport.TechnicalWarnings;
            warnings.ForeignAlphabetCharacters = foreignAlphabetCharacters;
            warnings.Extensions = extensions;
            warnings.MicroSpaces = microSpaces;
            warnings.WhiteCharacters = whiteCharacters;
            warnings.Other = other;
        }
    }

    private static void SetCoefficient(
        SimilarityCoefficientBuilderModel coefficient,
        string initialValue,
        string? finalValue)
    {
        coefficient.InitialValue = initialValue;
        coefficient.FinalValue = finalValue ?? initialValue;
    }
}
