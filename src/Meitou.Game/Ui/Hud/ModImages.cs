using Meitou.Data.Textures;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The image files the mods draw in the native HUD (<see cref="Modding.IMeitouCanvas.Image"/>): each read and uploaded the first time it is drawn and
/// kept as long as the HUD, under the map marker images' rules (<see cref="MarkerImagePaths"/>, <see cref="MarkerImageFile"/>). One that cannot be
/// shown is logged once and not tried again.
/// </summary>
internal sealed class ModImages(MeitouUiRenderer renderer) : IDisposable
{
    /// <summary>
    /// The mods' folders and the files each has used.
    /// </summary>
    readonly MarkerImagePaths _paths = new();

    /// <summary>
    /// The images by mod and the path it gave; null for one that cannot be shown.
    /// </summary>
    readonly Dictionary<(string Mod, string File), (GpuTexture Texture, SampledTexture Sampled)?> _images = [];

    /// <summary>
    /// Records the folder mod <paramref name="mod"/>'s images are named under.
    /// </summary>
    public void SetFolder(string mod, string folder) => _paths.SetFolder(mod, folder);

    /// <summary>
    /// Mod <paramref name="mod"/>'s image <paramref name="file"/> (a path relative to its folder), read on the first call; null when it cannot be
    /// shown.
    /// </summary>
    public SampledTexture? Find(string mod, string file)
    {
        if (!_images.TryGetValue((mod, file), out var image)) _images[(mod, file)] = image = Load(mod, file);

        return image?.Sampled;
    }

    /// <summary>
    /// Reads and uploads an image with its mip levels, or logs why it cannot be shown.
    /// </summary>
    (GpuTexture Texture, SampledTexture Sampled)? Load(string mod, string file)
    {
        if (Read(mod, file, out string problem) is { } image) return renderer.CreateRgbaTexture(image, file, mipmaps: true);

        Console.Error.WriteLine($"mod       {mod}: HUD image {file} is not shown: {problem}");
        return null;
    }

    /// <summary>
    /// Reads image <paramref name="file"/> of mod <paramref name="mod"/>; null with the <paramref name="problem"/> when it cannot be shown.
    /// </summary>
    RgbaImage? Read(string mod, string file, out string problem)
    {
        problem = _paths.Resolve(mod, file, MarkerImageFile.Problem, out string full) ?? "";
        if (problem.Length > 0) return null;

        try
        {
            return TextureLoader.LoadFile(full, allMips: false).Levels[0];
        }
        catch (Exception e)
        {
            problem = e.Message;
            return null;
        }
    }

    /// <summary>
    /// Frees the images' textures.
    /// </summary>
    public void Dispose()
    {
        foreach (var image in _images.Values) image?.Texture.Dispose();

        _images.Clear();
    }
}
