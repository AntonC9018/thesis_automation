using DocumentDatabase;
using Microsoft.Extensions.DependencyInjection;
using Anton.Utilities.DependencyInjection;
using ThesisReview.Common;
using UniversityModels;

namespace ThesisReview.TemplateFill;

public sealed class RenderBuilder<TBuilderModel, TTemplateModel>(
    ServiceCollection _services)

    where TBuilderModel : notnull
    where TTemplateModel : notnull
{
    public ServiceCollection Services => _services;

    public void NamingFunc(NamingFunc<TBuilderModel> namingFunc)
    {
        _services.AddNamingFunc(namingFunc);
    }

    public void AddOps<T>()
        where T : IBuilderOps<TBuilderModel, TTemplateModel>
    {
        _services.AddOps<T>();
    }

    public void SetTemplate(RequiredDocumentData data)
    {
        var builder = _services.AddOptions<FixedTemplateSelectorOptions<TBuilderModel>>();
        builder.Configure(x => x.DocumentData = data);
        _services.AddSingleton<ITemplateSelector<TBuilderModel>, FixedTemplateSelector<TBuilderModel>>();
    }

    public void LanguageTemplateSelector(
        Func<TBuilderModel, Language> selector,
        Action<LanguageTemplateSelectorOptions<TBuilderModel>> configure)
    {
        var builder = _services.AddOptions<LanguageTemplateSelectorOptions<TBuilderModel>>();
        builder.Configure(x => x.LanguageSelector = selector);
        builder.Configure(configure);
        _services.AddSingleton<ITemplateSelector<TBuilderModel>, LanguageTemplateSelector<TBuilderModel>>();
    }
}

public static class RenderBuilderExtensions
{
    extension (ServiceCollection services)
    {
        public void AddRender<TBuilderModel, TTemplateModel>(
            Action<RenderBuilder<TBuilderModel, TTemplateModel>> configure)

            where TBuilderModel : notnull
            where TTemplateModel : notnull
        {
            var x = new RenderBuilder<TBuilderModel, TTemplateModel>(services);
            configure(x);

            services.Register<RenderQueue<TBuilderModel, TTemplateModel>>(ServiceLifetime.Scoped)
                .AsService(ServiceType.Create<IRenderQueue<TBuilderModel>>())
                .AsService(ServiceType.Create<IRenderQueueFlush>());
        }
    }
}
