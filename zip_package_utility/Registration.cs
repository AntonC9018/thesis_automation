using DocumentDatabase;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using ThesisReview.Common;

namespace ThesisReview;

public static class Registration
{
    public static IServiceCollection Register(IServiceCollection services)
    {
        services.AddSingleton<UniquePathDocumentDb>();
        services.AddSingleton<DocumentDb>();
        services.AddSingleton<IDocumentDb>(sp => sp.GetRequiredService<UniquePathDocumentDb>());
        services.AddSingleton<RelatedDocuments>();
        services.AddSingleton<RelatedPaths>();

        services.AddSingleton<DocumentImportService>();
        services.AddSingleton<OutputBasePathService>();
        services.AddSingleton<ScannedPdfImageSplitter>();
        services.AddSingleton<ScannedImageDataLookup>();
        services.AddSingleton<ImageStudentLookup>();
        services.AddSingleton<PackageStudentLookup>();
        services.AddSingleton<StudentPackageWriter>();
        services.AddSingleton<ClassifiedPageStudentAssignmentService>();

        services.AddTransient<ScannedThesisDocumentsRecognizer>();
        services.AddSingleton<LimitedPool<ScannedThesisDocumentsRecognizer>>();
        services.AddSingleton<PooledObjectPolicy<ScannedThesisDocumentsRecognizer>, RecognizerPoolPolicy>();
        services.AddOptions<LimitedPoolSettings<ScannedThesisDocumentsRecognizer>>().Configure(opts =>
        {
            opts.Count = 8;
        });
        services.AddScoped<ScannedThesisDocumentClassifier>();
        return services;
    }
}
