using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// One diffuse texture's decoder and companion maps. The same precedence applies to world surfaces, worn items, icons, bodies and heads.
/// </summary>
internal readonly record struct PbrBinding(PbrMaterialSpec Spec, string? Mask, string? Emissive)
{
    /// <summary>
    /// Explicit layouts keep their decoder and supplied mask. A missing mask can still come from a compatible sidecar. Otherwise the
    /// asset's own layout overrides a mod-wide default, preserving explicit intensity and normal orientation.
    /// </summary>
    internal static PbrBinding Resolve(AssetLocator assets, PbrMaterialSpec spec, string? diffuse, string? mask = null, string? emissive = null)
    {
        if (spec.ExplicitVanilla || diffuse is null) return new(spec, mask, emissive);

        if (spec.ExplicitFcs)
        {
            mask ??= CompatibleMask(assets, diffuse, spec.Channels);
        }
        else if (assets.FindPbrSidecars(diffuse) is { } maps && PbrChannels.TryParsePreset(maps.Preset, out var channels))
        {
            spec = spec.WithChannels(channels);
            mask = PbrTexturePack.KeyFor(maps);
            emissive ??= maps.EmissivePath;
        }

        if (spec.IsPbr) emissive ??= assets.FindSidecar(diffuse, "_emissive");
        if (emissive is not null && !spec.HasEmissiveOverride)
            spec = spec with { EmissiveMult = PbrMaterialMode.DefaultRgbEmissiveMult };

        return new(spec, mask, emissive);
    }

    /// <summary>
    /// Explicit RMA records also supported masks named *_orm before the dedicated *_rma suffix existed.
    /// </summary>
    static string? CompatibleMask(AssetLocator assets, string diffuse, PbrChannels channels)
    {
        if (channels == PbrChannels.Orm) return PbrTexturePack.KeyFor(assets.FindPbrSidecars(diffuse, "orm"));
        if (channels == PbrChannels.Mra) return assets.FindPbrSidecars(diffuse, "mra")?.PackedPath;
        if (channels == PbrChannels.Mewa) return assets.FindPbrSidecars(diffuse, "mewa")?.PackedPath;
        if (channels == PbrChannels.Rma)
            return assets.FindPbrSidecars(diffuse, "rma")?.PackedPath ?? assets.FindSidecar(diffuse, "_orm");

        return null;
    }
}
