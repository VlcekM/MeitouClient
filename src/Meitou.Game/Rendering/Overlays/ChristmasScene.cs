using System.Numerics;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using static Meitou.Simulation.ChristmasState;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Collect the seasonal meshes after character posing, in the same camera and depth buffer as the world.
/// </summary>
sealed class ChristmasScene(GameHost host, ChristmasModels models)
{
    /// <summary>
    /// Visible prop instances for this frame.
    /// </summary>
    internal readonly List<(FestiveMesh.Surface[] Mesh, Vector3 At, Matrix4x4 Turn)> Draws = [];

    /// <summary>
    /// Drop meshes have a runtime key. Leave the item and its label in place while replacing the drawing.
    /// </summary>
    internal void HideWrappedItems()
    {
        var snapshot = host.Session.CurrentSnapshot;
        if (!snapshot.Rules.Christmas.Has(Gifts) || host.Gpu?.MarkersHidden == true) return;

        foreach (var item in snapshot.GroundItems)
            if (Wrapped(item, snapshot)) host.GroundItemSync.HiddenGroundKeys.Add(GroundItemSync.GroundId(item.Id));
    }

    /// <summary>
    /// Leave placed loot and severed limbs alone.
    /// </summary>
    internal static bool Wrapped(GroundItemSnapshot item, WorldSnapshot snapshot) =>
        snapshot.Rules.Christmas.Has(Gifts) && item.Dropped && item.Fall is null;

    /// <summary>
    /// A stable rotation shared by drawing and picking.
    /// </summary>
    internal static Quaternion GiftRotation(int id) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, id);

    /// <summary>
    /// The title uses local preferences even before a world is joined.
    /// </summary>
    internal void Prepare(WorldCamera camera)
    {
        Draws.Clear();
        if (host.TitleScreen.TitleVisible)
        {
            if (host.TitleScreen.ChristmasAnchor is { } anchor)
            {
                var toward = camera.Eye - anchor;
                float yaw = MathF.Atan2(toward.X, toward.Z);
                // The title ridge is a staged mesh above the terrain. Use its surface at the wanderer's feet.
                var offset = Vector3.Transform(new Vector3(12, -.3f, -3), Matrix4x4.CreateRotationY(yaw));
                Display(host.Config.ChristmasMask, anchor + offset, yaw, .33f, staged: true);
            }

            return;
        }

        var snapshot = host.Session.CurrentSnapshot;
        var state = snapshot.Rules.Christmas;
        if (state.Parts == 0) return;

        if (state.Has(Tree | Snowman) && host.PopData?.Sites.FirstOrDefault(t => t.Record.Id == "18919-Newwworld.mod") is { } hub
            && Vector3.DistanceSquared(camera.Eye, hub.Position) < 4000 * 4000)
        {
            // Keep the Wanderer start at the town centre clear.
            Display(state.Parts, hub.Position - new Vector3(45, 0, 27), 0, 1);
        }

        if (state.Has(Lights)) Roofs(camera.Eye);
        if (state.Has(Hats | Beards | Sleigh | Belly)) Costumes(snapshot, state);
        if (!state.Has(Gifts)) return;

        foreach (var item in snapshot.GroundItems)
        {
            if (!Wrapped(item, snapshot) || host.GroundItemSync.HiddenGround.Contains(item.Id)) continue;
            if (Vector3.DistanceSquared(camera.Eye, item.Position) > 1600 * 1600) continue;

            Draws.Add((models.Present, item.Position, Matrix4x4.CreateFromQuaternion(GiftRotation(item.Id))));
        }
    }

    /// <summary>
    /// Ground the two props independently on slopes.
    /// </summary>
    void Display(int parts, Vector3 at, float yaw, float size, bool staged = false)
    {
        var turn = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw);
        if ((parts & Tree) != 0) Draws.Add((models.Tree, staged ? at : Ground(at), turn));

        var beside = at + Vector3.Transform(new Vector3(21, 0, 11), turn);
        if ((parts & Snowman) != 0) Draws.Add((models.Snowman, staged ? beside : Ground(beside), turn));
    }

    /// <summary>
    /// Rendered terrain height at the prop's centre.
    /// </summary>
    Vector3 Ground(Vector3 at) => new(at.X, host.ActiveGround(at.X, at.Z), at.Z);

    /// <summary>
    /// Draw on posed, visible humanoids only.
    /// </summary>
    void Costumes(WorldSnapshot snapshot, ChristmasState state)
    {
        if (host.ActiveCharacters is not { } characters) return;

        foreach (var c in snapshot.Characters)
        {
            if (!c.IsPlayer || c.Animal || host.Interiors.HiddenIndoors.Contains(c.Id)) continue;

            long key = host.Characters.DrawKey(c.Id);
            bool rider = state.Rider == c.Id && state.Has(Sleigh) && c.Body is not { Dead: true };
            if (rider) Draws.Add((models.Sleigh, host.Characters.DrawnPosition(c), Matrix4x4.CreateRotationY(c.Yaw)));
            if (state.Undressed.Contains(c.Faction)) continue;

            if (characters.CostumeFrame(key, "Bip01 Head") is { } head)
            {
                if (state.Has(Hats)) Draws.Add((models.Hat, head.Translation, head));
                if (state.Has(Beards)) Draws.Add((models.Beard, head.Translation, head));
            }

            if (rider && state.Has(Belly) && characters.CostumeFrame(key, "Bip01 Spine") is { } spine)
                Draws.Add((models.Belly, spine.Translation, spine));
        }
    }

    /// <summary>
    /// Run one or more scallops along each loaded exterior edge near the camera.
    /// </summary>
    void Roofs(Vector3 eye)
    {
        if (host.ActiveObjects is not { } objects) return;

        foreach (var room in objects.LoadedInteriors())
        {
            var points = room.Footprint;
            if (points.Length < 3 || host.Interiors.InteriorFloors.ContainsKey(room.PlacementId)) continue;
            if (Vector2.DistanceSquared(points[0], new(eye.X, eye.Z)) > 650 * 650) continue;

            for (int i = 0; i < points.Length; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Length];
                float length = Vector2.Distance(a, b);
                if (length < 10) continue;

                int count = Math.Clamp((int)MathF.Round(length / 40), 1, 8);
                var turn = Matrix4x4.CreateScale(length / (40 * count), 1, 1) * Matrix4x4.CreateRotationY(MathF.Atan2(a.Y - b.Y, b.X - a.X));
                for (int j = 0; j < count; j++)
                {
                    var p = Vector2.Lerp(a, b, (j + .5f) / count);
                    Draws.Add((models.Garland, new(p.X, room.YMax + 2, p.Y), turn));
                }
            }
        }
    }
}
