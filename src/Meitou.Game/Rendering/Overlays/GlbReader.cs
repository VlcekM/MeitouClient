using System.Numerics;
using Meitou.Data.Textures;
using SharpGLTF.Schema2;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Read a static GLB scene into the marker buffer. A textured prop shares one embedded base colour image across its primitives.
/// </summary>
sealed class GlbReader
{
    /// <summary>
    /// Mesh instances in the default scene, including children of transform-only nodes.
    /// </summary>
    readonly Node[] _nodes;

    /// <summary>
    /// Open a self-contained glTF 2.0 binary, without a resolver for external resources.
    /// </summary>
    internal GlbReader(string path)
    {
        using var stream = File.OpenRead(path);
        var scene = ModelRoot.ReadGLB(stream).DefaultScene;
        _nodes = Node.Flatten(scene)
            .Where(n => n.Mesh != null)
            .ToArray();

        if (_nodes.Length == 0) throw new InvalidDataException($"No meshes in {path}.");
    }

    /// <summary>
    /// Append all meshes of a standalone prop in the caller's coordinate frame.
    /// </summary>
    internal RgbaImage AppendTextured(List<float> data, Matrix4x4 placement)
    {
        SharpGLTF.Schema2.Image? image = null;
        foreach (var node in _nodes)
        {
            var world = node.WorldMatrix * placement;
            foreach (var primitive in node.Mesh.Primitives)
            {
                var channel = BaseColour(primitive);
                var source = channel.Texture?.PrimaryImage;
                if (source == null || channel.TextureCoordinate != 0 || (image != null && image != source))
                    throw new InvalidDataException("A textured prop requires one base colour atlas on TEXCOORD_0.");

                image = source;
                Append(data, primitive, world, true);
            }
        }

        if (image == null) throw new InvalidDataException("Missing GLB base colour atlas.");

        return TextureLoader.LoadImage(image.Content.Content.ToArray());
    }

    /// <summary>
    /// Append each material of a named prop separately. The caller assigns its shader finish.
    /// </summary>
    internal IEnumerable<(string Material, Vector4 Colour, int First, int Count)> AppendPainted(List<float> data, string name)
    {
        var node = _nodes.Single(n => n.Name == name);
        foreach (var primitive in node.Mesh.Primitives)
        {
            int first = data.Count / 6;
            Append(data, primitive, node.WorldMatrix, false);

            yield return (primitive.Material.Name, BaseColour(primitive).Color, first, data.Count / 6 - first);
        }
    }

    /// <summary>
    /// Select the glTF material's base colour independently of image order.
    /// </summary>
    static MaterialChannel BaseColour(MeshPrimitive primitive) =>
        primitive.Material?.FindChannel("BaseColor") ?? throw new InvalidDataException("Missing GLB base colour.");

    /// <summary>
    /// Expand indexed triangles with inverse-transpose normals. A reflected instance needs the opposite winding.
    /// </summary>
    static void Append(List<float> data, MeshPrimitive primitive, Matrix4x4 world, bool textured)
    {
        if (!Matrix4x4.Invert(world, out var inverse)) throw new InvalidDataException("Singular GLB transform.");
        var normalMatrix = Matrix4x4.Transpose(inverse);
        bool mirrored = world.GetDeterminant() < 0;
        var positions = primitive.GetVertexAccessor("POSITION")?.AsVector3Array();
        var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
        var uv = textured ? primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array() : null;
        if (positions == null || normals == null || textured && uv == null)
            throw new InvalidDataException("Missing GLB vertex attributes.");

        int start = data.Count;
        foreach (var (a, b, c) in primitive.GetTriangleIndices())
        {
            Vertex(a);
            Vertex(mirrored ? c : b);
            Vertex(mirrored ? b : c);
        }

        if (start == data.Count) throw new InvalidDataException("Expected GLB triangles.");

        void Vertex(int i)
        {
            var p = Vector3.Transform(positions[i], world);
            var n = Vector3.Normalize(Vector3.TransformNormal(normals[i], normalMatrix));
            data.Add(p.X);
            data.Add(p.Y);
            data.Add(p.Z);

            // The marker's second float3 is either a normal or UV plus an exactly representable RGB24 normal.
            if (uv != null) n = new Vector3(uv[i], ChristmasModels.PackedNormal(n));

            data.Add(n.X);
            data.Add(n.Y);
            data.Add(n.Z);
        }
    }
}
