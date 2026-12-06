using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Water;

namespace Meitou.Game.Effects;

/// <summary>
/// Posed bodies reaching into the water, for the <c>contactfoam</c> switch's waves (docs/render-water.md "Wakes and ripples"). Display only.
/// </summary>
sealed class WaterWakes(GameHost host)
{
    /// <summary>
    /// How far above the water a character's feet may be and still reach it (a body lying in it, a leg stepping in).
    /// </summary>
    const float WaterReachAbove = 2;

    /// <summary>
    /// One character's capsules in the water this frame, refilled per character.
    /// </summary>
    readonly List<WaterBody> _waterBodies = [];

    /// <summary>
    /// Once a frame: the posed bodies near what the camera looks at that reach into the water; the field's window follows the camera's target.
    /// </summary>
    internal void UpdateWakes()
    {
        if (!WaterContact.Enabled || host.Gpu.Water?.Ripples is not { } ripples || host.Gpu.Characters is not { } characters)
            return;

        var focus = host.Camera.Target;
        ripples.Begin(focus);
        float reach = WaterRipples.Reach + 20;
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            if (MathF.Abs(c.Position.X - focus.X) > reach || MathF.Abs(c.Position.Z - focus.Z) > reach) continue;
            if (c.Position.Y > WorldWater.Height + WaterReachAbove || c.Appearance is null) continue;

            _waterBodies.Clear();
            characters.WaterCapsules(host.Characters.DrawKey(c.Id), WorldWater.Height, WaterRipples.BodyDepth, _waterBodies);
            ripples.AddBody(CollectionsMarshal.AsSpan(_waterBodies));
        }
    }
}
