using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Upscalers;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The FidelityFX API descriptors Meitou hands across the library boundary match the C headers byte for byte: FSR 4 against the FSR SDK 2.4.0
/// headers (Kits/FidelityFX/api/include, upscalers/include), FSR 3.1 and frame generation against the FidelityFX SDK 1.1.4 headers
/// (ffx-api/include/ffx_api). The numbers are <c>sizeof</c> and <c>offsetof</c> printed by a C++ program compiled against those headers on x64.
/// </summary>
public class FfxApiLayoutTests
{
    /// <summary>
    /// One descriptor: Meitou's struct, the SDK and header struct it mirrors, its size and its fields' offsets (Meitou's field names).
    /// </summary>
    public sealed record Layout(Type Type, string Header, int Size, (string Field, int Offset)[] Fields);

    /// <summary>
    /// Every descriptor that crosses the library boundary, by the header struct it mirrors.
    /// </summary>
    static readonly Layout[] Layouts =
    [
        new(typeof(FfxApi.Header), "2.4.0 ffxApiHeader", 16, [("Type", 0), ("Next", 8)]),
        new(typeof(FfxApi.Dimensions), "2.4.0 FfxApiDimensions2D", 8, [("Width", 0), ("Height", 4)]),
        new(typeof(FfxApi.Coords), "2.4.0 FfxApiFloatCoords2D", 8, [("X", 0), ("Y", 4)]),
        new(typeof(FfxApi.Rect), "2.4.0 FfxApiRect2D", 16, [("Left", 0), ("Top", 4), ("Width", 8), ("Height", 12)]),
        new(typeof(FfxApi.ResourceDescription), "2.4.0 FfxApiResourceDescription", 32,
            [("Type", 0), ("Format", 4), ("Width", 8), ("Height", 12), ("Depth", 16), ("MipCount", 20), ("Flags", 24), ("Usage", 28)]),
        new(typeof(FfxApi.Resource), "2.4.0 FfxApiResource", 48, [("Handle", 0), ("Description", 8), ("State", 40)]),
        new(typeof(FfxApi.DeviceContext), "2.4.0 VkDeviceContext", 24, [("Device", 0), ("PhysicalDevice", 8), ("DeviceProcAddr", 16)]),
        new(typeof(FfxApi.BackendVkDesc), "2.4.0 ffxCreateBackendVKDesc", 40, [("Header", 0), ("Device", 16)]),
        new(typeof(FfxApi.CreateUpscaleDesc), "2.4.0 ffxCreateContextDescUpscale", 48,
            [("Header", 0), ("Flags", 16), ("MaxRenderSize", 20), ("MaxUpscaleSize", 28), ("Message", 40)]),
        new(typeof(FfxApi.DispatchUpscaleDesc), "2.4.0 ffxDispatchDescUpscale", 432,
            [("Header", 0), ("CommandList", 16), ("Color", 24), ("Depth", 72), ("MotionVectors", 120), ("Exposure", 168), ("Reactive", 216),
            ("TransparencyAndComposition", 264), ("Output", 312), ("JitterOffset", 360), ("MotionVectorScale", 368), ("RenderSize", 376),
            ("UpscaleSize", 384), ("EnableSharpening", 392), ("Sharpness", 396), ("FrameTimeDelta", 400), ("PreExposure", 404), ("Reset", 408),
            ("CameraNear", 412), ("CameraFar", 416), ("CameraFovAngleVertical", 420), ("ViewSpaceToMetersFactor", 424), ("Flags", 428)]),
        new(typeof(FfxApi.GetVersionsDesc), "2.4.0 ffxQueryDescGetVersions", 56,
            [("Header", 0), ("CreateDescType", 16), ("Device", 24), ("OutputCount", 32), ("VersionIds", 40), ("VersionNames", 48)]),
        new(typeof(FfxApi.OverrideVersionDesc), "2.4.0 ffxOverrideVersion", 24, [("Header", 0), ("VersionId", 16)]),
        new(typeof(FfxApi.ProviderVersionDesc), "2.4.0 ffxQueryGetProviderVersion", 32, [("Header", 0), ("VersionId", 16), ("VersionName", 24)]),
        new(typeof(FfxApi.UpscaleVersionDesc), "2.4.0 ffxCreateContextDescUpscaleVersion", 24, [("Header", 0), ("Version", 16)]),
        new(typeof(FfxApi.BackendVkDesc), "1.1.4 ffxCreateBackendVKDesc", 40, [("Header", 0), ("Device", 16)]),
        new(typeof(FfxApi.Header), "1.1.4 ffxApiHeader", 16, [("Type", 0), ("Next", 8)]),
        new(typeof(FfxApi.Dimensions), "1.1.4 FfxApiDimensions2D", 8, [("Width", 0), ("Height", 4)]),
        new(typeof(FfxApi.Coords), "1.1.4 FfxApiFloatCoords2D", 8, [("X", 0), ("Y", 4)]),
        new(typeof(FfxApi.Rect), "1.1.4 FfxApiRect2D", 16, [("Left", 0), ("Top", 4), ("Width", 8), ("Height", 12)]),
        new(typeof(FfxApi.ResourceDescription), "1.1.4 FfxApiResourceDescription", 32,
            [("Type", 0), ("Format", 4), ("Width", 8), ("Height", 12), ("Depth", 16), ("MipCount", 20), ("Flags", 24), ("Usage", 28)]),
        new(typeof(FfxApi.Resource), "1.1.4 FfxApiResource", 48, [("Handle", 0), ("Description", 8), ("State", 40)]),
        new(typeof(FfxApi.CreateUpscaleDesc), "1.1.4 ffxCreateContextDescUpscale", 48,
            [("Header", 0), ("Flags", 16), ("MaxRenderSize", 20), ("MaxUpscaleSize", 28), ("Message", 40)]),
        new(typeof(FfxApi.DispatchUpscaleDesc), "1.1.4 ffxDispatchDescUpscale", 432,
            [("Header", 0), ("CommandList", 16), ("Color", 24), ("Depth", 72), ("MotionVectors", 120), ("Exposure", 168), ("Reactive", 216),
            ("TransparencyAndComposition", 264), ("Output", 312), ("JitterOffset", 360), ("MotionVectorScale", 368), ("RenderSize", 376),
            ("UpscaleSize", 384), ("EnableSharpening", 392), ("Sharpness", 396), ("FrameTimeDelta", 400), ("PreExposure", 404), ("Reset", 408),
            ("CameraNear", 412), ("CameraFar", 416), ("CameraFovAngleVertical", 420), ("ViewSpaceToMetersFactor", 424), ("Flags", 428)]),
        new(typeof(FrameGeneration.VersionDesc), "2.4.0 ffxCreateContextDescFrameGenerationVersion", 24,
            [("Header", 0), ("Version", 16)]),
        new(typeof(FrameGeneration.PrepareV2Desc), "2.4.0 ffxDispatchDescFrameGenerationPrepareV2", 232,
            [("Prepare", 0), ("Position", 184), ("Up", 196), ("Right", 208), ("Forward", 220)]),
        new(typeof(FrameGeneration.CreateDesc), "1.1.4 ffxCreateContextDescFrameGeneration", 40,
            [("Header", 0), ("Flags", 16), ("DisplaySize", 20), ("MaxRenderSize", 28), ("BackBufferFormat", 36)]),
        new(typeof(FrameGeneration.ConfigureDesc), "1.1.4 ffxConfigureDescFrameGeneration", 144,
            [("Header", 0), ("SwapChain", 16), ("PresentCallback", 24), ("PresentCallbackUserContext", 32), ("FrameGenerationCallback", 40),
            ("FrameGenerationCallbackUserContext", 48), ("FrameGenerationEnabled", 56), ("AllowAsyncWorkloads", 57), ("HudLessColor", 64),
            ("Flags", 112), ("OnlyPresentGenerated", 116), ("GenerationRect", 120), ("FrameId", 136)]),
        new(typeof(FrameGeneration.PrepareDesc), "1.1.4 ffxDispatchDescFrameGenerationPrepare", 184,
            [("Header", 0), ("FrameId", 16), ("Flags", 24), ("CommandList", 32), ("RenderSize", 40), ("JitterOffset", 48), ("MotionVectorScale", 56),
            ("FrameTimeDelta", 64), ("UnusedReset", 68), ("CameraNear", 72), ("CameraFar", 76), ("CameraFovAngleVertical", 80),
            ("ViewSpaceToMetersFactor", 84), ("Depth", 88), ("MotionVectors", 136)]),
        new(typeof(FrameGeneration.CameraInfoDesc), "1.1.4 ffxDispatchDescFrameGenerationPrepareCameraInfo", 64,
            [("Header", 0), ("Position", 16), ("Up", 28), ("Right", 40), ("Forward", 52)]),
        new(typeof(FfxSwapchain.QueueInfo), "1.1.4 VkQueueInfoFFXAPI", 24, [("Queue", 0), ("FamilyIndex", 8), ("SubmitFunc", 16)]),
        new(typeof(FfxSwapchain.CreateDesc), "1.1.4 ffxCreateContextDescFrameGenerationSwapChainVK", 248,
            [("Header", 0), ("PhysicalDevice", 16), ("Device", 24), ("Swapchain", 32), ("Allocator", 40), ("CreateInfo", 48), ("GameQueue", 152),
            ("AsyncComputeQueue", 176), ("PresentQueue", 200), ("ImageAcquireQueue", 224)]),
        new(typeof(FfxSwapchain.RegisterUiDesc), "1.1.4 ffxConfigureDescFrameGenerationSwapChainRegisterUiResourceVK", 72,
            [("Header", 0), ("Ui", 16), ("Flags", 64)]),
        new(typeof(FfxSwapchain.FunctionsQuery), "1.1.4 ffxQueryDescSwapchainReplacementFunctionsVK", 72,
            [("Header", 0), ("Create", 16), ("Destroy", 24), ("GetImages", 32), ("Acquire", 40), ("Present", 48), ("SetHdrMetadata", 56),
            ("GetLastPresentCount", 64)]),
    ];

    [Fact]
    public void Every_descriptor_has_the_size_and_offsets_of_its_header_struct()
    {
        var wrong = new List<string>();
        foreach (var l in Layouts)
        {
            int size = Marshal.SizeOf(l.Type);
            if (size != l.Size) wrong.Add($"{l.Header}: size {size}, header {l.Size}");
            foreach (var (field, offset) in l.Fields)
            {
                int at = (int)Marshal.OffsetOf(l.Type, field);
                if (at != offset) wrong.Add($"{l.Header}.{field}: offset {at}, header {offset}");
            }
        }

        Assert.Empty(wrong);
    }
}
