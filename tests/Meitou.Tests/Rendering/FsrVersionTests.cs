using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Upscalers;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Which FSR runs (docs/render-post.md "FSR 4"): the FSR 4 provider picked from the library's list, the Auto rule, and the version travelling
/// with the upscale options.
/// </summary>
public class FsrVersionTests
{
    [Fact]
    public void Frame_generation_selects_ml_provider_from_its_own_version_list()
    {
        Assert.Equal((2UL, "4.0.2 (fsr4fg-vk)"), FfxApi.Newest4([(1, "3.1.6"), (2, "4.0.2 (fsr4fg-vk)")]));
    }

    [Fact]
    public void Library_file_paths_keep_the_other_providers_in_the_same_folder()
    {
        string dir = Path.GetTempPath();
        string upscale = Path.Combine(dir, FfxApi.Fsr4LibraryName);
        string generation = Path.Combine(dir, FfxApi.Fsr4FrameGenerationLibraryName);
        string legacy = Path.Combine(dir, "custom-legacy-runtime");

        Assert.Equal(upscale, FfxApi.UnderFfxPath(generation, FfxApi.Fsr4LibraryName));
        Assert.Equal(generation, FfxApi.UnderFfxPath(upscale, FfxApi.Fsr4FrameGenerationLibraryName));
        Assert.Equal(legacy, FfxApi.UnderFfxPath(legacy, FfxApi.Sdk1LibraryName));
        Assert.Equal(generation, FfxApi.UnderFfxPath(legacy, FfxApi.Fsr4FrameGenerationLibraryName));
    }

    [Fact]
    public void The_newest_4_x_provider_is_picked_by_number_and_its_name_may_carry_a_suffix()
    {
        (ulong, string)[] listed = [(1, "3.1.6"), (2, "4.0.3 (fsr4up-vk)"), (3, "4.1.2 (fsr4up-vk)"), (4, "2.3.4"), (5, "4.1.0")];

        Assert.Equal((3UL, "4.1.2 (fsr4up-vk)"), FfxApi.Newest4(listed));

        // Compared as text, 4.9.1 would rank above 4.10.0.
        Assert.Equal((2UL, "4.10.0"), FfxApi.Newest4([(1, "4.9.1"), (2, "4.10.0")]));
        Assert.Equal((1UL, "4.10.0"), FfxApi.Newest4([(1, "4.10.0"), (2, "4.9.1")]));
    }

    [Fact]
    public void No_provider_is_picked_when_none_is_4_x()
    {
        Assert.Null(FfxApi.Newest4([(1, "3.1.6"), (2, "2.3.4"), (3, "40.1")]));
        Assert.Null(FfxApi.Newest4([]));
    }

    [Theory]
    [InlineData(FsrVersion.Auto, true, true, FsrVersion.Fsr4)]
    [InlineData(FsrVersion.Auto, true, false, FsrVersion.Fsr31)]
    [InlineData(FsrVersion.Auto, false, true, FsrVersion.Fsr31)]
    [InlineData(FsrVersion.Auto, false, false, FsrVersion.Fsr31)]
    [InlineData(FsrVersion.Fsr4, false, false, FsrVersion.Fsr4)]
    [InlineData(FsrVersion.Fsr31, true, true, FsrVersion.Fsr31)]
    public void Auto_runs_FSR_4_only_on_an_AMD_GPU_that_can_run_one_of_its_networks(FsrVersion asked, bool amd, bool fsr4Network, FsrVersion runs)
    {
        Assert.Equal(runs, VendorUpscalers.FsrVersionFor(asked, amd, fsr4Network));
    }

    [Fact]
    public void Copying_upscale_options_keeps_the_FSR_version()
    {
        var copy = new UpscaleOptions();
        copy.CopyFrom(new UpscaleOptions { FsrVersion = FsrVersion.Fsr4 });

        Assert.Equal(FsrVersion.Fsr4, copy.FsrVersion);
    }
}
