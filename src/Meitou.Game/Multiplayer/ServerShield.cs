using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The community server shield, in the same 18-pixel coordinates for both game UI renderers.
/// </summary>
static class ServerShield
{
    /// <summary>
    /// The Faithful overlay control that carries the shield and its tooltip.
    /// </summary>
    internal const string ControlType = "ServerShield";

    /// <summary>
    /// Clockwise rim, followed by a dark check. Both polygons fan out from their first vertex.
    /// </summary>
    internal static void Draw(UiRect box, Vector4 gold, Action<Vector2, Vector2, Vector2, Vector4> triangle)
    {
        Vector2 At(float x, float y) => new(box.X + x * box.Width / 18, box.Y + y * box.Height / 18);

        Fill([At(9, 1), At(16, 3.5f), At(16, 8), At(15, 11.5f), At(13, 14), At(9, 17), At(5, 14), At(3, 11.5f), At(2, 8), At(2, 3.5f)], gold);
        Fill([At(8, 12), At(4.5f, 8.5f), At(6, 7), At(8, 9), At(12, 5), At(13.5f, 6.5f)], new(0.14f, 0.1f, 0.07f, gold.W));

        void Fill(ReadOnlySpan<Vector2> points, Vector4 colour)
        {
            for (int i = 2; i < points.Length; i++) triangle(points[0], points[i - 1], points[i], colour);
        }
    }
}
