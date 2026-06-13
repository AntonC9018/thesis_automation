using System.Text;
using DocxConversion;
using ScheduleLib.Helper;
using SimpleName;
using UniversityModels;
using ThesisReview;
using WordPdfConversion;
using DocumentDatabase;
using ThesisReview.TemplateFill;
using ThesisReview.Common;
using Common;

namespace Aviz;

public readonly record struct TemplateModelCreationError(
    DocumentId DocumentId,
    Exception InnerException);

public readonly struct TemplateModelCreationErrorSink(ErrorSink Sink)
{
    public void AddError(DocxPdfConversionError error)
    {
        Sink.Add(error);
    }
}

public record struct AvizBuilderOperations() 
    : IBuilderOps<AvizBuilderModel, AvizTemplateDataModel>
{
    public AvizTemplateDataModel? Build(AvizBuilderModel model, TemplateModelBuildContext context)
    {
        var map = context.Localization.Get(model.Language);

        string GetSpecialtyCode()
        {
            return ThesisTemplateData.GetSpecialtyCode(model.Thesis);
        }

        string ConvertRichText1(RichTextInterpolatedStringHandler t)
        {
            return ConvertRichText(t.Build());
        }
        string ConvertRichText(IRichTextNode? t)
        {
            if (t == null)
            {
                return "";
            }
            var sb = new StringBuilder();
            t.ToRawXmlForInterpolation(sb, new()
                    {
                    });
            return sb.ToString();
        }

        string GetTemplatePath()
        {
            if (model.Language == Language.Ru)
            {
                return "data/aviz_template_ru.docx";
            }
            throw new NotSupportedException(model.Language.ToString());
        }

        string GetThesisName()
        {
            var x = model.Thesis.ThesisName[model.Language];
            if (x == null)
            {
                throw new InvalidOperationException($"Thesis name for {model.Language} not specified");
            }
            var rt = RichTextFactory.Caps(x);
            var ret = ConvertRichText(rt);
            return ret;
        }

        string Name(OneForEachEnumMemberArray<Language, Name?> name)
        {
            var x = name[model.Language];
            if (x == null)
            {
                throw new InvalidOperationException($"Student name for {model.Language} not specified");
            }
            return x.ToString(new()
                    {
                    IncludePatronymic = false,
                    });
        }

        string Conclusion()
        {
            if (model.ConclusionSectionOverride is { } c)
            {
                return ConvertRichText(c);
            }

            if (model.Language == Language.Ru)
            {
                return ConvertRichText1($"""
                {model.GetThesisTypeNominative(context.Localization)} соответствует всем требованиям, предъявляемым к данному виду работ.
                """);
            }
            else
            {
                throw new NotImplementedException();
            }
        }

        string Contents()
        {
            if (model.ContentsOverviewOverride is { } c)
            {
                return ConvertRichText(c);
            }
            var thesis = map.MapThesisType(model.Thesis.Degree, Case.Genitive);
            var specialty = map.MapSpecialty(model.Thesis.Specialty);
            var relevance = model.RelevanceExplanation!;
            return ConvertRichText1($"""
                    Тема {thesis} полностью соответствует специальности «{specialty}».
                    Актуальность исследования {relevance}.
                    """);
        }

        string Formatting()
        {
            if (model.FormattingOverviewOverride is { } f)
            {
                return ConvertRichText(f);
            }

            if (model.Language == Language.Ru)
            {
                string chapterText = model.Thesis.ChapterCount switch
                {
                    1 => "одну",
                    2 => "две",
                    3 => "три",
                    4 => "четыре",
                    _ => throw new NotSupportedException(),
                };
                var appendices = model.Thesis.HasAppendices ? ", приложения" : "";

                return ConvertRichText1($"""
                        {model.GetThesisTypeNominative(context.Localization)} включает титульный лист, содержание, введение, {chapterText} основные главы, 
                        выводы, библиографию{appendices} и декларацию об ответственности. 
                        Материал изложен последовательно, структура работы логична и обеспечивает достижение поставленной цели исследования.
                        """);
            }
            throw new NotImplementedException();
        }

        string Grade()
        {
            if (model.GradeSectionOverride is { } g)
            {
                return ConvertRichText(g);
            }

            if (model.Language == Language.Ru)
            {
                return model.Grade switch
                {
                    10 => ConvertRichText1($"Автор работы заслуживает высшей оценки: 10 (десять)."),
                    9 => ConvertRichText1($"Автор работы заслуживает высокой оценки: 9 (девять)."),
                    8 => ConvertRichText1($"Автор работы заслуживает хорошей оценки: 8 (восемь)."),
                    _ => throw new NotImplementedException(),
                };
            }
            throw new NotImplementedException();
        }

        string Quality()
        {
            if (model.QualityOverviewOverride is { } q)
            {
                return ConvertRichText(q);
            }

            if (model.Language == Language.Ru)
            {
                var whatDidWithResults = model.WhatDidWithResults!;
                return ConvertRichText1($"""
                        Полученные результаты {whatDidWithResults}.
                        Представленные решения являются обоснованными как с технической, так и с практической точки зрения.
                        """);
            }
            throw new NotImplementedException();
        }

        string Responsibility()
        {
            if (model.ResponsibilityOverviewOverride is { } r)
            {
                return ConvertRichText(r);
            }

            var learnedWhileWorking = model.LearnedWhileWriting!;
            if (model.Language == Language.Ru)
            {
                string a = model.Thesis.StudentGender switch
                {
                    Gender.Male => "",
                    Gender.Female => "а",
                    _ => throw new NotSupportedException(),
                };
                if (model.Language == Language.Ru)
                {
                    return ConvertRichText1($"""
                            Автор диссертации {model.FormattedStudentNameInTargetLanguage()} проявил{a} себя как ответственный, дисциплинированный и заинтересованный студент.
                            В процессе выполнения работы {learnedWhileWorking},
                            своевременно выполнял{a} поставленные задачи и учитывал{a} рекомендации научного руководителя.
                            """);
                }
            }
            throw new NotImplementedException();
        }

        string Relevance()
        {
            if (model.RelevanceOverviewOverride is { } r)
            {
                return ConvertRichText(r);
            }

            if (model.Language == Language.Ru)
            {
                return ConvertRichText1($"""
                        Работа обладает прикладной ценностью, поскольку {model.AppliedValue!}. 
                        {model.PracticalUses!}
                        """);
            }
            throw new NotImplementedException();
        }

        var renderModel = new AvizTemplateDataModel
        {
            Specialty = map.MapSpecialty(model.Thesis.Specialty),
            DegreeTypeGenitive = map.MapThesisType(model.Thesis.Degree, Case.Genitive),
            Group = model.Thesis.Group.Value,
            SpecialtyCode = GetSpecialtyCode(),
            TodaysDate = model.Date.ToString("dd.MM.yy"),
            ThesisName = GetThesisName(),
            StudentName = Name(model.Thesis.StudentName),
            TeacherName = Name(model.Thesis.TeacherName),
            TeacherQualification = map.MapTeacherQualification(model.Thesis.TeacherQualification),
            ConclusionsSection = Conclusion(),
            ContentsOverview = Contents(),
            FormattingOverview = Formatting(),
            GradeSection = Grade(),
            QualityOverview = Quality(),
            RelevanceOverview = Relevance(),
            ResponsibilityOverview = Responsibility(),
        };
        return renderModel;
    }

    public bool Validate(AvizBuilderModel model, TemplateModelBuildContext context)
    {
        var m = model;
        var h = new ValidationHelper();
        h.MissingCheck(m.Date);
        // h.MissingCheck(m.ContentsOverview);
        // h.MissingCheck(m.QualityOverview);
        // h.MissingCheck(m.RelevanceOverview);
        // h.MissingCheck(m.FormattingOverview);
        // h.MissingCheck(m.ResponsibilityOverview);
        // h.MissingCheck(m.ConclusionSection);
        // h.MissingCheck(m.GradeSection);
        if (m.GradeSectionOverride == null)
        {
            h.MissingCheck(m.Grade);
        }

        if (m.Grade is { } g
                && (g < 5 || g > 10))
        {
            h.AddError(nameof(m.Grade), "Must be between 5 and 10");
        }

        if (m.ContentsOverviewOverride == null)
        {
            h.MissingCheck(m.RelevanceExplanation);
        }

        if (m.FormattingOverviewOverride == null)
        {
            if (!m.FormattingFullyCorresponds)
            {
                h.AddError(nameof(m.FormattingFullyCorresponds), "Must be not null when override is specified.");
            }
        }

        if (m.RelevanceOverviewOverride == null)
        {
            h.MissingCheck(m.AppliedValue);
            h.MissingCheck(m.PracticalUses);
        }
        return h.WriteToSink(context.ErrorSink, new("Aviz"));
    }
}


public static class AvizRenderExtensions
{
    extension(AvizBuilder builder)
    {
        public AvizTemplateDataModel? Build(LocalizationProvider localization)
        {
            var model = builder.Model;
        }
    }

    extension (AvizBuilderModel model)
    {
        public string FormattedStudentNameInTargetLanguage()
        {
            var student = model.Thesis.StudentName[model.Language];
            if (student == null)
            {
                throw new InvalidOperationException("Student name not specified for the target language");
            }
            var studentName = student.ToString(new()
            {
                IncludePatronymic = false,
            });
            return studentName;
        }

        public string GetThesisTypeNominative(LocalizationProvider provider)
        {
            var map = provider.Get(model.Language);
            ReadOnlySpan<char> thesis1 = map.MapThesisType(model.Thesis.Degree, Case.Nominative);
            string thesis = $"{char.ToUpper(thesis1[0])}{thesis1[1 ..]}";
            return thesis;
        }
    }
}

public sealed class AvizTemplateDataModel
{
    public required string SpecialtyCode { get; set; }
    public required string Specialty { get; set; }
    public required string DegreeTypeGenitive { get; set; }
    public required string Group { get; set; }
    public required string ThesisName { get; set; }
    public required string StudentName { get; set; }
    public required string TeacherName { get; set; }
    public required string TeacherQualification { get; set; }
    public required string ContentsOverview { get; set; }
    public required string QualityOverview { get; set; }
    public required string RelevanceOverview { get; set; }
    public required string FormattingOverview { get; set; }
    public required string ResponsibilityOverview { get; set; }
    public required string ConclusionsSection { get; set; }
    public required string GradeSection { get; set; }
    public required string TodaysDate { get; set; }
}

public sealed class DocxConversionQueue
{
    public UniquePathDocumentDb Db { get; }

    public DocxConversionQueue(UniquePathDocumentDb db)
    {
        Db = db;
    }
}

public sealed class ValidationContextFactory
{
    public ValidationContext Create()
    {
        throw new NotImplementedException();
    }
}

public sealed class ValidationContext : IAsyncDisposable
{
    private PageCountValidator? _validator;

    public ValueTask DisposeAsync()
    {
        throw new NotImplementedException();
    }

    public void PrepareBatch<TModel>(TemplateFillBatch<TModel> batch)
        where TModel : notnull
    {
    }
}

public sealed class PageCountValidator
{
    private readonly IDocxPdfConverter _converter;

    public PageCountValidator(IDocxPdfConverter converter)
    {
        _converter = converter;
    }

    public ValueTask Before<TModel>(TemplateFillBatch<TModel> batch, ErrorSink errorSink)
        where TModel : notnull
    {
        return ValueTask.CompletedTask;
    }

    public void After<TModel>(TemplateFillBatch<TModel> batch, ErrorSink errorSink)
        where TModel : notnull
    {
        foreach (var doc in batch.Documents)
        {
            var outputDoc = batch.Db.Get(doc.OutputDocumentId);
            var pdfPath 
            var pdfDoc = batch.Db.EnsureDocument();
        }
    }
}


public sealed class AvizQueueContext()
{
    public required Func<AvizBuilderModel, string> NamingFunc { get; set; }
    public required Func<FormularBuilderModel, string> FormularNamingFunc { get; set; }
    public required LocalizationProvider Localization { get; set; }
    public bool OpenInExplorer { get; set; } = true;
    public required DocxConversionQueue Queue { get; set; }
    public required ValidationContextFactory ValidationContextFactory { get; set; }
    public required IDocxPdfConverter PdfConverter { get; set; } 
    public required ErrorSink ErrorSink { get; set; }
    public required UniquePathDocumentDb DocumentDb { get; set; }
    public required DocumentBatchBuilder Batch { get; set; }
    public TemplateFillBatchBuilderModel<AvizTemplateDataModel> AvizBatch { get; set; } = new();
    public TemplateFillBatchBuilderModel<FormularTemplateDataModel> FormularBatch { get; set; } = new();

    public TemplateFillBatchBuilder<AvizTemplateDataModel> AvizBatchBuilder() 
        => AvizBatch.Builder(DocumentDb.Source, new());
    public TemplateFillBatchBuilder<FormularTemplateDataModel> FormularBatchBuilder() 
        => FormularBatch.Builder(DocumentDb.Source, new());
}
