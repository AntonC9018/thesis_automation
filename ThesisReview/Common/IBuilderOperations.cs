using Common;
using ThesisReview.Common;

namespace Aviz;

public readonly record struct TemplateModelBuildContext(
    LocalizationProvider Localization,
    ErrorSink ErrorSink);

public interface IBuilderOps<in TModel, out TOutputModel>
{
    public bool Validate(TModel model, TemplateModelBuildContext context);
    public TOutputModel? Build(TModel model, TemplateModelBuildContext context);
}

