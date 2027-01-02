using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Shade cloth and elevated scaffolds attached to the arena's plated walls. Each panel runs along local +Z, with +X outside.
/// </summary>
static class ArenaGallery
{
    /// <summary>
    /// One gallery on each long side of the stands. The two approaches remain permanently open.
    /// </summary>
    internal static void Attach(GameDatabase db, BuildingPlacement building, List<PlacedMesh> parts)
    {
        const string prefix = HubDistrict.Prefix + HubArena.Gallery;
        if (!building.InstanceId.StartsWith(prefix, StringComparison.Ordinal) || parts.Count == 0) return;
        if (!int.TryParse(building.InstanceId.AsSpan(prefix.Length), out int panel)) return;

        var local = parts[0].Transform;
        int bay = panel % 6;
        if (bay == 3)
        {
            // Both towers sit astride the wall. The upper walk boards carry an awning only on the west side.
            Add("47922-Newwworld.mod", new(-5, -12, 78), MathF.PI / 2, new(0.79f, 0.83f, 1));
            if (panel == 9) Add("12855-nodes_otto.mod", new(-5, 116, 78), 0, new(1.05f, 1.05f, 1.55f));
            Add("5205-TwoStorey.mod", new(-81, -18, 78), 0, new(1, 1.2f, 1.22f));
        }
        else if (bay is 2 or 4)
        {
            float yaw = bay == 2 ? 0.12f : -0.08f;
            if (panel == 4) Add("12856-nodes_otto.mod", new(-73, -7, 85), yaw, new(1.52f, 1.65f, 1.92f));
            else Add("18027-small_changes_otto.mod", new(-68, -14, 78), yaw, new(1.18f, 1.36f, 1.02f));
        }
        else
        {
            Add("12855-nodes_otto.mod", new(-68, -3, bay == 1 ? 57 : 99), 0, new(1.6f, 1.5f, 1.26f));
        }

        void Add(string record, Vector3 offset, float yaw, Vector3 scale)
        {
            if (db.Find(record) is not { } source) return;

            var transform = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(offset) * local;
            foreach (var part in WorldObjectLayout.Building(db, source, building.InstanceId, Vector3.Zero, Quaternion.Identity))
            {
                if (part.RenderHidden || part.DoorIndex >= 0) continue;
                parts.Add(part with { Transform = part.Transform * transform });
            }
        }
    }
}
