using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gpu.Core;

/// <summary>
/// The feature structs of the extensions FSR 4's networks use: <c>VK_KHR_cooperative_matrix</c> and <c>VK_EXT_shader_float8</c> (the FP8 network),
/// and compute shader derivatives (FSR 4's auto exposure, and two INT8 networks' prepass). A local of <see cref="VulkanDevice"/>'s device creation,
/// queried and enabled with its feature chain, which points into it; each struct is in the chain only where the device lists its extension.
/// </summary>
internal unsafe struct UpscalerFeatures
{
    /// <summary>
    /// <c>VK_KHR_cooperative_matrix</c>'s features.
    /// </summary>
    public PhysicalDeviceCooperativeMatrixFeaturesKHR CooperativeMatrix;

    /// <summary>
    /// <c>VK_EXT_shader_float8</c>'s features.
    /// </summary>
    public PhysicalDeviceShaderFloat8FeaturesEXT Float8;

    /// <summary>
    /// <c>VK_KHR_compute_shader_derivatives</c>'s features (<c>VK_NV_compute_shader_derivatives</c>'s are the same struct and type).
    /// </summary>
    public PhysicalDeviceComputeShaderDerivativesFeaturesKHR Derivatives;

    /// <summary>
    /// <c>VK_EXT_shader_image_atomic_int64</c>'s features for ML frame generation.
    /// </summary>
    public PhysicalDeviceShaderImageAtomicInt64FeaturesEXT ImageAtomicInt64;

    /// <summary>
    /// The extension a struct's features come from (null: the device does not list it, and the struct stays out of the chain).
    /// </summary>
    public string? CooperativeMatrixExtension, Float8Extension, DerivativesExtension, ImageAtomicInt64Extension;

    /// <summary>
    /// The structs to query on a device that lists the extensions <paramref name="have"/>.
    /// </summary>
    public static UpscalerFeatures For(HashSet<string> have) => new()
    {
        CooperativeMatrix = new PhysicalDeviceCooperativeMatrixFeaturesKHR { SType = StructureType.PhysicalDeviceCooperativeMatrixFeaturesKhr },
        Float8 = new PhysicalDeviceShaderFloat8FeaturesEXT { SType = StructureType.PhysicalDeviceShaderFloat8FeaturesExt },
        Derivatives = new PhysicalDeviceComputeShaderDerivativesFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceComputeShaderDerivativesFeaturesKhr,
        },
        ImageAtomicInt64 = new PhysicalDeviceShaderImageAtomicInt64FeaturesEXT
        {
            SType = StructureType.PhysicalDeviceShaderImageAtomicInt64FeaturesExt,
        },
        ImageAtomicInt64Extension = Listed(have, "VK_EXT_shader_image_atomic_int64"),
        CooperativeMatrixExtension = Listed(have, "VK_KHR_cooperative_matrix"),
        Float8Extension = Listed(have, "VK_EXT_shader_float8"),
        DerivativesExtension = Listed(have, "VK_KHR_compute_shader_derivatives") ?? Listed(have, "VK_NV_compute_shader_derivatives"),
    };

    /// <summary>
    /// Whether the FP8 network's features of these extensions are supported (read after the query): cooperative matrices, FP8 and FP8
    /// cooperative matrices.
    /// </summary>
    public readonly bool Fp8 => CooperativeMatrix.CooperativeMatrix && Float8.ShaderFloat8 && Float8.ShaderFloat8CooperativeMatrix;

    /// <summary>
    /// Whether linear compute derivative groups are supported (read after the query).
    /// </summary>
    public readonly bool ComputeDerivatives => Derivatives.ComputeDerivativeGroupLinear;

    /// <summary>
    /// The queried structs as create structs: what the upscalers use, where supported and <paramref name="fsr4"/> can run, and nothing else; the
    /// 64-bit image atomics only for its frame generation (<paramref name="frameGeneration"/>).
    /// </summary>
    public void Enable(bool fsr4, bool frameGeneration)
    {
        CooperativeMatrix = new PhysicalDeviceCooperativeMatrixFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceCooperativeMatrixFeaturesKhr,
            PNext = CooperativeMatrix.PNext,
            CooperativeMatrix = fsr4 && CooperativeMatrix.CooperativeMatrix,
        };
        Float8 = new PhysicalDeviceShaderFloat8FeaturesEXT
        {
            SType = StructureType.PhysicalDeviceShaderFloat8FeaturesExt,
            PNext = Float8.PNext,
            ShaderFloat8 = fsr4 && Float8.ShaderFloat8,
            ShaderFloat8CooperativeMatrix = fsr4 && Float8.ShaderFloat8CooperativeMatrix,
        };
        ImageAtomicInt64 = new PhysicalDeviceShaderImageAtomicInt64FeaturesEXT
        {
            SType = StructureType.PhysicalDeviceShaderImageAtomicInt64FeaturesExt,
            PNext = ImageAtomicInt64.PNext,
            ShaderImageInt64Atomics = frameGeneration && ImageAtomicInt64.ShaderImageInt64Atomics,
        };
        Derivatives = new PhysicalDeviceComputeShaderDerivativesFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceComputeShaderDerivativesFeaturesKhr,
            PNext = Derivatives.PNext,
            ComputeDerivativeGroupLinear = fsr4 && Derivatives.ComputeDerivativeGroupLinear,
        };
    }

    /// <summary>
    /// Adds the extensions whose features are enabled to the device's <paramref name="names"/>.
    /// </summary>
    public readonly void AddExtensions(List<string> names)
    {
        if (CooperativeMatrixExtension is { } coop && CooperativeMatrix.CooperativeMatrix) names.Add(coop);
        if (Float8Extension is { } float8 && Float8.ShaderFloat8) names.Add(float8);
        if (ImageAtomicInt64Extension is { } atomics && ImageAtomicInt64.ShaderImageInt64Atomics) names.Add(atomics);
        if (DerivativesExtension is { } derivatives && ComputeDerivatives) names.Add(derivatives);
    }

    /// <summary>
    /// <paramref name="extension"/> when the device lists it, else null.
    /// </summary>
    static string? Listed(HashSet<string> have, string extension) => have.Contains(extension) ? extension : null;
}
