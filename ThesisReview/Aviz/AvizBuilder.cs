using Common;
using ThesisReview;
using ThesisReview.Common;
using UniversityModels;

namespace Aviz;

public sealed class AvizBuilder(AvizBuilderModel model)
{
    public static AvizBuilder Create(ThesisInfoBuilder thesis)
    {
        return new AvizBuilder(new(thesis.Model));
    }

    public AvizBuilderModel Model { get; } = model;
}

public sealed class AvizBuilderModel(ThesisInfoBuilderModel thesis) : IValidate
{
    public ThesisInfoBuilderModel Thesis { get; } = thesis;
    public Language Language { get; set; } = Language.Ro;
    public DateOnly Date { get; set; }
    public IRichTextNode? ContentsOverviewOverride { get; set; }
    public IRichTextNode? QualityOverviewOverride { get; set; }
    public IRichTextNode? RelevanceOverviewOverride { get; set; }
    public IRichTextNode? FormattingOverviewOverride { get; set; }
    public IRichTextNode? ResponsibilityOverviewOverride { get; set; }
    public IRichTextNode? ConclusionSectionOverride { get; set; }
    public IRichTextNode? GradeSectionOverride { get; set; }

    public int? Grade { get; set; }
    public IRichTextNode? LearnedWhileWriting { get; set; }
    public bool FormattingFullyCorresponds { get; set; } = true;
    // Работа обладает прикладной ценностью, поскольку
    public IRichTextNode? AppliedValue { get; set; }
    public IRichTextNode? PracticalUses { get; set; }
    public IRichTextNode? RelevanceExplanation { get; set; }
    public IRichTextNode? WhatDidWithResults { get; set; }

}

public static class AvizBuilderExtensions
{
    extension(AvizBuilder builder)
    {
        public void Language(Language language)
        {
            builder.Model.Language = language;
        }

        public void Date(DateOnly date)
        {
            builder.Model.Date = date;
        }

        public void ContentsOverviewOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.ResponsibilityOverviewOverride(rt.Build());
        }

        public void ContentsOverviewOverride(IRichTextNode richText)
        {
            builder.Model.ContentsOverviewOverride = richText;
        }

        public void QualityOverviewOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.ResponsibilityOverviewOverride(rt.Build());
        }

        public void QualityOverviewOverride(IRichTextNode richText)
        {
            builder.Model.QualityOverviewOverride = richText;
        }

        public void RelevanceOverviewOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.ResponsibilityOverviewOverride(rt.Build());
        }

        public void RelevanceOverviewOverride(IRichTextNode richText)
        {
            builder.Model.RelevanceOverviewOverride = richText;
        }

        public void FormattingOverviewOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.ResponsibilityOverviewOverride(rt.Build());
        }

        public void FormattingOverviewOverride(IRichTextNode richText)
        {
            builder.Model.FormattingOverviewOverride = richText;
        }

        public void ResponsibilityOverviewOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.ResponsibilityOverviewOverride(rt.Build());
        }

        public void ResponsibilityOverviewOverride(IRichTextNode richText)
        {
            builder.Model.ResponsibilityOverviewOverride = richText;
        }

        public void ConclusionSectionOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.ConclusionSectionOverride(rt.Build());
        }

        public void ConclusionSectionOverride(IRichTextNode richText)
        {
            builder.Model.ConclusionSectionOverride = richText;
        }

        public void GradeSectionOverride(RichTextInterpolatedStringHandler rt)
        {
            builder.GradeSectionOverride(rt.Build());
        }

        public void GradeSectionOverride(IRichTextNode richText)
        {
            builder.Model.GradeSectionOverride = richText;
        }

        public void LearnedWhileWriting(RichTextInterpolatedStringHandler rt)
        {
            builder.LearnedWhileWriting(rt.Build());
        }

        public void LearnedWhileWriting(IRichTextNode richText)
        {
            builder.Model.LearnedWhileWriting = richText;
        }

        public void Grade(int grade)
        {
            builder.Model.Grade = grade;
        }

        public void AppliedValueExplanation(RichTextInterpolatedStringHandler rt)
        {
            builder.AppliedValueExplanation(rt.Build());
        }

        public void AppliedValueExplanation(IRichTextNode richText)
        {
            builder.Model.AppliedValue = richText;
        }

        public void PracticalUses(RichTextInterpolatedStringHandler rt)
        {
            builder.PracticalUses(rt.Build());
        }

        public void PracticalUses(IRichTextNode richText)
        {
            builder.Model.PracticalUses = richText;
        }

        public void RelevanceExplanation(RichTextInterpolatedStringHandler rt)
        {
            builder.RelevanceExplanation(rt.Build());
        }

        public void RelevanceExplanation(IRichTextNode richText)
        {
            builder.Model.RelevanceExplanation = richText;
        }

        public void WhatDidWithResults(RichTextInterpolatedStringHandler rt)
        {
            builder.WhatDidWithResults(rt.Build());
        }

        public void WhatDidWithResults(IRichTextNode richText)
        {
            builder.Model.WhatDidWithResults = richText;
        }
    }
}
