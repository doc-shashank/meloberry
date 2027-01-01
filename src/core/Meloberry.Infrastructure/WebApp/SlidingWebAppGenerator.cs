using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.WebApp.Pipeline;

namespace Meloberry.Infrastructure.WebApp;

public sealed class SlidingWebAppGenerator(
    IHostMetadataProvider metadataProvider,
    ChainTransactionManager? transactionManager = null,
    IExternalSessionPreviewProvider? externalSessionPreviewProvider = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null) : IWebAppGenerator
{
    private readonly WebPayloadBuilder _payloadBuilder = new(metadataProvider, externalSessionPreviewProvider);
    private readonly WebBundleWriter _bundleWriter = new(metadataProvider, transactionManager, workingDirectoryProvider);

    public async Task<Result<string>> GenerateForSessionAsync(
        StudySession session,
        string storageDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory,
        bool includeAllThemes = true,
        string? themeOverride = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins = null,
        bool singleFile = false,
        string sessionMode = "standard")
    {
        try
        {
            var buildResult = await _payloadBuilder.BuildAsync(
                session,
                storageDirectory,
                layouts,
                slideOrigins,
                singleFile,
                sessionMode,
                themeOverride,
                cancellationToken);

            return await _bundleWriter.WriteBundleAsync(
                buildResult,
                storageDirectory,
                outputDirectory,
                includeAllThemes,
                singleFile,
                cancellationToken);
        }
        catch (MarkdownComplexityException ex)
        {
            return new Error("Build.MarkdownTooComplex", ex.Message, ErrorType.Validation);
        }
    }
}
