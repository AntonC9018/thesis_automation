using Common;
using Microsoft.Extensions.DependencyInjection;
using ThesisReview.Common;
using ScheduleLib.DependencyInjection;

namespace Aviz;

public readonly record struct TemplateModelBuildContext(
    LocalizationProvider Localization,
    ErrorSink ErrorSink);

public interface IBuilderOpsBase
{
}
public interface IBuilderOps<in TModel, out TOutputModel> : IBuilderOpsBase
{
    public bool Validate(TModel model, TemplateModelBuildContext context);
    public TOutputModel? Build(TModel model, TemplateModelBuildContext context);
}

public static class BuilderOpsRegistration
{
    public static void AddOps<T>(this IServiceCollection collection)
        where T : IBuilderOpsBase
    {
        collection.RegisterRequiredImplementationsOfGenericService<T>(
            typeof(IBuilderOpsBase),
            typeof(IBuilderOps<,>),
            ServiceLifetime.Singleton);
    }
}

