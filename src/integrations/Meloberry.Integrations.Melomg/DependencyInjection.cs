using Meloberry.Application.Abstractions;
using Melomg.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meloberry.Integrations.Melomg;

public static class DependencyInjection
{
    public static IServiceCollection AddMelomgIntegration(
        this IServiceCollection services,
        Action<MelomgStorageOptions>? configure = null)
    {
        global::Melomg.Application.DependencyInjection.AddApplication(services);
        global::Melomg.Infrastructure.DependencyInjection.AddInfrastructure(services, configure);

        services.Replace(ServiceDescriptor.Singleton<global::Melomg.Application.Abstractions.IWorkingDirectoryProvider>(sp =>
        {
            var hostWorkingDirectory = sp.GetService<IWorkingDirectoryProvider>();
            return hostWorkingDirectory is not null
                ? new BridgedMelomgWorkingDirectoryProvider(hostWorkingDirectory)
                : new WorkingDirectoryProvider();
        }));

        services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, MelomgPdfFigureExtractionAdapter>());
        return services;
    }

    private sealed class BridgedMelomgWorkingDirectoryProvider(IWorkingDirectoryProvider inner)
        : global::Melomg.Application.Abstractions.IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => inner.GetCurrentDirectory();
        public string NormalizeDirectoryPath(string? explicitPath) => inner.NormalizeDirectoryPath(explicitPath);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public bool FileExists(string path) => inner.FileExists(path);
    }
}
