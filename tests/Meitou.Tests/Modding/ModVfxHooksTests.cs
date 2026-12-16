using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Particles;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// Unit tests for display-side VFX hooks: <see cref="EffectAnchor.AtFullResolution"/>, <see cref="ModDecals"/>, and <see cref="ModTracers"/>.
/// </summary>
public class ModVfxHooksTests
{
    [Fact]
    public void EffectAnchor_AtFullResolution_sets_flag_and_preserves_anchor_key()
    {
        var baseAnchor = EffectAnchor.At(new Vector3(10, 2, -5));
        var fullRes = baseAnchor.AtFullResolution();

        Assert.False(baseAnchor.FullResolution);
        Assert.True(fullRes.FullResolution);
        Assert.Equal(baseAnchor.Offset, fullRes.Offset);
        Assert.Equal(baseAnchor.Kind, fullRes.Kind);
    }

    [Fact]
    public void ModDecals_validates_bounds_enforces_cap_and_drains_into_TerrainDecalStore()
    {
        var decals = new ModDecals();

        // Invalid inputs rejected
        Assert.False(decals.Add(TerrainDecalType.Splash, new Vector3(float.NaN, 0, 0), Vector2.UnitX, 1f, 0xFF000000u, 30f));
        Assert.False(decals.Add(TerrainDecalType.Splash, Vector3.Zero, Vector2.UnitX, 0f, 0xFF000000u, 30f));
        Assert.False(decals.Add(TerrainDecalType.Splash, Vector3.Zero, Vector2.UnitX, 1f, 0xFF000000u, 0.1f));

        // Zero direction defaults cleanly; cap enforced
        for (int i = 0; i < ModDecals.MaxPerFrame; i++)
            Assert.True(decals.Add(TerrainDecalType.Splash, new Vector3(i, 0, 0), Vector2.Zero, 1.5f, 0xFF101010u, 45f));
        Assert.False(decals.Add(TerrainDecalType.Splash, Vector3.Zero, Vector2.UnitY, 1.5f, 0xFF101010u, 45f));

        var sizes = new (int, int)[5][];
        for (int i = 0; i < sizes.Length; i++) sizes[i] = [(64, 64)];
        var store = new TerrainDecalStore(sizes);

        int drained = decals.Drain(store);
        Assert.Equal(ModDecals.MaxPerFrame, drained);
        Assert.Equal(0, decals.Count);
        Assert.True(store.Count >= ModDecals.MaxPerFrame);
    }

    [Fact]
    public void ModTracers_validates_bounds_enforces_cap_and_drains_into_list()
    {
        var tracers = new ModTracers();

        Assert.False(tracers.Add(new Vector3(float.PositiveInfinity, 0, 0), Vector3.Zero, 0.1f, Vector4.One));
        Assert.False(tracers.Add(Vector3.Zero, Vector3.UnitZ, 0f, Vector4.One));

        for (int i = 0; i < ModTracers.MaxPerFrame; i++)
            Assert.True(tracers.Add(new Vector3(0, 1, i), new Vector3(0, 1, i - 2), 0.15f, new Vector4(1, 0.8f, 0.2f, 1)));
        Assert.False(tracers.Add(Vector3.Zero, Vector3.UnitZ, 0.15f, Vector4.One));

        var target = new List<ParticleRenderer.Tracer>();
        int drained = tracers.Drain(target);
        Assert.Equal(ModTracers.MaxPerFrame, drained);
        Assert.Equal(ModTracers.MaxPerFrame, target.Count);
        Assert.Equal(0, tracers.Count);
    }
}
