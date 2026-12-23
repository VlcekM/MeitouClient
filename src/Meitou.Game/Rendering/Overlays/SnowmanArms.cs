using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Surface = Meitou.Game.Rendering.Overlays.ChristmasModels.Surface;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Skin the installed Skeleton Arms once into the shared decoration buffer. No character, animation clock or FCS edit is needed.
/// </summary>
static class SnowmanArms
{
    /// <summary>
    /// Textured marker finish for the shared limb diffuse map.
    /// </summary>
    internal const int Finish = 7;

    /// <summary>
    /// Keep the workshop arms unless both replacements, the bind rig and their texture are available.
    /// </summary>
    internal static Surface[] Fit(List<float> data, Surface[] original, Func<string, string?> find, out RgbaImage? atlas)
    {
        atlas = null;
        if (find("ROBOT-ARM_LEFT_Male.mesh") is not { } left || find("ROBOT-ARM_RIGHT_Male.mesh") is not { } right
            || find("male_skeleton.skeleton") is not { } skeleton || find("Skeleton_MarkII_Limb-Replacer_DIF_HI.dds") is not { } texture)
            return original;

        int start = data.Count;
        try
        {
            var rig = new SkeletonRig(OgreSkeletonReader.ReadFile(skeleton));
            Append(data, rig, left, "L", new(3.1f, 8.4f, 0), 91, 150, 164);
            Append(data, rig, right, "R", new(-3.1f, 8.4f, 0), -70, -112, -98);

            var dds = DdsReader.ReadFile(texture);
            if (dds.Width != dds.Height) throw new InvalidDataException("Expected a square limb atlas.");

            int level = 0;
            while (level + 1 < dds.MipCount && dds.Width >> level > 1024) level++;
            atlas = DdsDecoder.Decode(dds, 0, level);

            var arms = new Surface(start / 6, (data.Count - start) / 6, new Vector4(Vector3.One, Finish));
            return [.. Body(data, original), arms];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
        {
            Console.Error.WriteLine($"Snowman using workshop arms: {e.Message}");
            data.RemoveRange(start, data.Count - start);
            atlas = null;
            return original;
        }
    }

    /// <summary>
    /// The workshop's pewter belongs entirely to the arms. Its brass and leather arm fittings lie beyond the four-unit body radius.
    /// Compact only those mixed groups, leaving the shared buffer offsets for the other decorations unchanged.
    /// </summary>
    static IEnumerable<Surface> Body(List<float> data, Surface[] original)
    {
        foreach (var surface in original)
        {
            var paint = surface.Paint;
            if (paint.W == 1 && paint.Z > paint.X) continue;

            int end = surface.First + surface.Count;
            int write = surface.First;
            for (int i = surface.First; i < end; i += 3)
            {
                if (MathF.Abs(data[i * 6]) > 4) continue;

                if (i != write)
                {
                    for (int j = 0; j < 18; j++) data[write * 6 + j] = data[i * 6 + j];
                }

                write += 3;
            }

            if (write > surface.First) yield return surface with { Count = write - surface.First };
        }
    }

    /// <summary>
    /// Rotate each joint around its bind pivot and attach it at the posed end of its parent. Angles are absolute in the snowman's front plane.
    /// </summary>
    static void Append(List<float> data, SkeletonRig rig, string path, string side, Vector3 shoulder, float upper, float lower, float hand)
    {
        var pose = new Dictionary<int, Matrix4x4>();
        var joint = shoulder;
        var parent = Matrix4x4.Identity;
        foreach (var (name, angle) in new[] { ("UpperArm", upper), ("Forearm", lower), ("Hand", hand) })
        {
            int bone = rig.Handle("Bip01 " + side + " " + name) ?? throw new InvalidDataException("Missing arm joint.");
            var pivot = rig.BindPosition[bone];
            if (pose.Count > 0) joint = Vector3.Transform(pivot, parent);

            // Turn the waving hand about its local arm axis so that the palm faces out.
            var twist = side == "L" && name == "Hand" ? Matrix4x4.CreateRotationY(-1.25f) : Matrix4x4.Identity;
            var rotation = twist * Matrix4x4.CreateRotationZ(angle * MathF.PI / 180);
            parent = Matrix4x4.CreateTranslation(-pivot) * rotation * Matrix4x4.CreateTranslation(joint);
            pose.Add(bone, parent);
        }

        int start = data.Count;
        var mesh = OgreMeshReader.ReadFile(path);
        foreach (var sub in mesh.SubMeshes)
        {
            if (sub.Operation != OgreOperationType.TriangleList) continue;

            var vertices = sub.VertexData ?? mesh.SharedVertexData ?? throw new InvalidDataException("Missing arm vertices.");
            var weights = sub.UseSharedVertices ? mesh.BoneAssignments : sub.BoneAssignments;
            Skin(data, vertices, weights, sub.Indices.Indices, pose);
        }

        if (start == data.Count) throw new InvalidDataException("Empty arm mesh.");
    }

    /// <summary>
    /// Blend both position and normal with the mesh's shoulder, elbow and wrist weights before expanding the indexed triangles.
    /// </summary>
    static void Skin(List<float> data, OgreVertexData vertices, List<OgreBoneAssignment> weights, uint[] indices, Dictionary<int, Matrix4x4> pose)
    {
        if (vertices.ReadPositions() is not { } positions || vertices.Find(OgreVertexSemantic.Normal) is not { } normals
            || vertices.Find(OgreVertexSemantic.TextureCoordinates) is not { } texcoords || indices.Length % 3 != 0)
            throw new InvalidDataException("Incomplete arm mesh.");

        var n = vertices.ReadFloats(normals);
        var uv = vertices.ReadFloats(texcoords);
        var points = new Vector3[positions.Length];
        var directions = new Vector3[positions.Length];
        foreach (var weight in weights)
        {
            if (!pose.TryGetValue(weight.BoneIndex, out var matrix)) throw new InvalidDataException("Unexpected arm joint.");

            uint i = weight.VertexIndex;
            var normal = new Vector3(n[i * 3], n[i * 3 + 1], n[i * 3 + 2]);
            points[i] += Vector3.Transform(positions[i], matrix) * weight.Weight;
            directions[i] += Vector3.TransformNormal(normal, matrix) * weight.Weight;
        }

        foreach (uint i in indices)
        {
            if (directions[i].LengthSquared() < 1e-8f) throw new InvalidDataException("Missing arm weights.");

            var point = points[i];
            var normal = Vector3.Normalize(directions[i]);
            data.AddRange([point.X, point.Y, point.Z, uv[i * 2], uv[i * 2 + 1], PackedNormal(normal)]);
        }
    }

    /// <summary>
    /// Encode the marker shader's RGB24 normal as an exact float.
    /// </summary>
    static int PackedNormal(Vector3 n)
    {
        static int Pack(float value) => (int)MathF.Round((value + 1) * 127.5f);

        return Pack(n.X) | Pack(n.Y) << 8 | Pack(n.Z) << 16;
    }
}
