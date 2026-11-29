using Microsoft.Extensions.DependencyInjection;
using ModelingToolkit.Core.IO;

namespace ModelingToolkit.IO.Gltf;

/// <summary>Registration of the glTF format, shared by the applications.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the reader and the writer of glTF files; the reader needs an <see cref="IGltfSceneReader"/> registered
    /// with the geometry kernel.
    /// </summary>
    public static IServiceCollection AddGltf(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentReader, GltfReader>();
        services.AddSingleton<IDocumentWriter, GltfWriter>();
        return services;
    }
}
