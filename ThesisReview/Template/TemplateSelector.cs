using DocumentDatabase;
using Microsoft.Extensions.Options;
using ScheduleLib.Helper;
using UniversityModels;

namespace ThesisReview.TemplateFill;

public interface ITemplateSelector<TBuilderModel>
    where TBuilderModel : notnull
{
    public DocumentId SelectTemplate(TBuilderModel model);
}

public sealed class LanguageTemplateSelectorOptions<TBuilderModel>
    where TBuilderModel : notnull
{
    public SparseArray<Language, RequiredDocumentData> DocumentData { get; } = new();
    public required Func<TBuilderModel, Language> LanguageSelector { get; set; }
}

public sealed class LanguageTemplateSelector<TBuilderModel>
    : ITemplateSelector<TBuilderModel>

    where TBuilderModel : notnull
{
    public SparseArray<Language, DocumentId> Documents { get; }
    private readonly Func<TBuilderModel, Language> _languageSelector;

    public LanguageTemplateSelector(
        IOptions<LanguageTemplateSelectorOptions<TBuilderModel>> options,
        IDocumentDb documentDb)
    {
        Documents = new();
        var val = options.Value;
        _languageSelector = val.LanguageSelector;

        foreach (var x in val.DocumentData)
        {
            var doc = documentDb.EnsureDocument(x.Value);
            Documents.Add(x.Key, doc.Id);
        }
    }

    public DocumentId SelectTemplate(TBuilderModel model)
    {
        var lang = _languageSelector(model);
        if (!Documents.TryGet(lang, out var ret))
        {
            throw new NotSupportedException($"Language {lang} not supported");
        }
        return ret;
    }
}

// TODO: Use a template key for the key, not T
public sealed class FixedTemplateSelectorOptions<TBuilderModel>
    where TBuilderModel : notnull
{
    public required RequiredDocumentData DocumentData { get; set; }
}

public sealed class FixedTemplateSelector<TBuilderModel> : ITemplateSelector<TBuilderModel>
    where TBuilderModel : notnull
{
    private readonly DocumentId _documentId;

    public FixedTemplateSelector(
        IOptions<FixedTemplateSelectorOptions<TBuilderModel>> opts,
        IDocumentDb db)
    {
        // TODO: Have some sort of reference counting to delete unreferenced docs.
        _documentId = db.EnsureDocument(opts.Value.DocumentData).Id;
    }

    public DocumentId SelectTemplate(TBuilderModel model)
    {
        return _documentId;
    }
}

