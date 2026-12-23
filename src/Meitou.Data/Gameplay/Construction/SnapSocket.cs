using System.Globalization;
using System.Numerics;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// A joining edge of a building (Meitou only, docs/modding.md "Snap sockets"): a point in its own unscaled model space, the turn about Y that points
/// out of the edge (radians, 0 along +Z), and the name of the joint it makes.
/// </summary>
public readonly record struct SnapSocket(Vector3 Position, float Yaw, string Joint)
{
    /// <summary>
    /// Whether a socket of this joint takes one of <paramref name="other"/>: the same name, or for a name ending in <c>+</c> or <c>-</c> the one with
    /// the opposite sign.
    /// </summary>
    public bool Takes(SnapSocket other)
    {
        if (Joint.Length == 0 || Joint.Length != other.Joint.Length) return false;

        char partner = Joint[^1] switch { '+' => '-', '-' => '+', var same => same };
        return other.Joint[^1] == partner && Joint.AsSpan(0, Joint.Length - 1).SequenceEqual(other.Joint.AsSpan(0, other.Joint.Length - 1));
    }

    /// <summary>
    /// Reads <c>x,y,z,yaw[,joint]</c> entries (yaw in degrees) separated by semicolons; an entry without a joint makes the joint
    /// <paramref name="kit"/>. One that does not read, or names no joint either way, is left out.
    /// </summary>
    internal static IReadOnlyList<SnapSocket> Read(string text, string kit)
    {
        if (text.Length == 0) return [];

        kit = kit.Trim();
        var sockets = new List<SnapSocket>();
        foreach (string entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = entry.Split(',', StringSplitOptions.TrimEntries);
            string joint = fields.Length == 5 ? fields[4] : kit;
            if (fields.Length is not (4 or 5) || joint.Length == 0 || !Number(fields[0], out float x) || !Number(fields[1], out float y)
                || !Number(fields[2], out float z) || !Number(fields[3], out float degrees)) continue;

            sockets.Add(new SnapSocket(new Vector3(x, y, z), MathF.IEEERemainder(degrees, 360) * (MathF.PI / 180), joint));
        }

        return sockets;
    }

    /// <summary>
    /// A finite number, written the same way in every language.
    /// </summary>
    static bool Number(string text, out float number) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && float.IsFinite(number);
}
