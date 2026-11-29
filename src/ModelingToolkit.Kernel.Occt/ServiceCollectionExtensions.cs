using Microsoft.Extensions.DependencyInjection;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.IO.Gltf;
using ModelingToolkit.Kernel.Occt.IO;

namespace ModelingToolkit.Kernel.Occt;

/// <summary>Registration of the OpenCASCADE services, shared by the applications.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the OpenCASCADE geometry kernel and its reader of the scenes of glTF files, which the glTF format
    /// (<see cref="IO.Gltf.ServiceCollectionExtensions.AddGltf"/>) reads them with.
    /// </summary>
    public static IServiceCollection AddOpenCascade(this IServiceCollection services)
    {
        services.AddSingleton<IGeometryKernel, OcctKernel>();
        services.AddSingleton<IGltfSceneReader, OcctGltfSceneReader>();
        return services;
    }
}
