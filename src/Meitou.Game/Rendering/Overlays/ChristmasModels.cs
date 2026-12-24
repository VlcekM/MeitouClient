using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Christmas props in the shared marker vertex buffer on both graphics backends.
/// </summary>
sealed class ChristmasModels
{
    /// <summary>
    /// A contiguous group of triangles with one paint colour.
    /// </summary>
    internal readonly record struct Surface(int First, int Count, Vector4 Paint);

    /// <summary>
    /// Static props ship beside the client, independently of Kenshi's files and the working directory.
    /// </summary>
    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Christmas");

    /// <summary>
    /// Seamless weathering masks, sleigh upholstery and decorated tree.
    /// </summary>
    internal readonly RgbaImage Masks, Boards, TreeAtlas;

    /// <summary>
    /// Spine-relative deformation shared by the body and its skinned clothing.
    /// </summary>
    internal static readonly LookBulge BellyShape = new("Bip01 Spine", new Vector3(0, 2.08f, -.55f), 5, 2.05f)
    {
        Stretch = new Vector3(.92f, 1, 2.8f),
    };

    /// <summary>
    /// Installed limb diffuse map when the snowman uses Skeleton Arms.
    /// </summary>
    internal readonly RgbaImage? Arms;

    /// <summary>
    /// Prop ranges reused across frames and instances.
    /// </summary>
    internal readonly Surface[] Present, Sleigh, Tree, Snowman, Garland, Reins, Traces, Spark;

    /// <summary>
    /// Keep the front deck at the rider attachment and place the tree stand on the ground.
    /// </summary>
    internal ChristmasModels(List<float> data, Func<string, string?> find)
    {
        Masks = TextureLoader.LoadFile(Path.Combine(Folder, "Weathering.png")).Levels[0];
        Sleigh = Textured(data, nameof(Sleigh), new(0, .192f, -.30f), 30, 5, out Boards);
        Tree = Textured(data, nameof(Tree), new(0, .5f, 0), 65, 6, out TreeAtlas);

        var workshop = new GlbReader(Path.Combine(Folder, "Workshop.glb"));
        Present = Painted(workshop, data, nameof(Present));
        Snowman = SnowmanArms.Fit(data, Painted(workshop, data, nameof(Snowman)), find, out Arms);
        Garland = Painted(workshop, data, nameof(Garland));
        Traces = Painted(workshop, data, nameof(Traces));
        Spark = Painted(workshop, data, nameof(Spark));
        Reins = Painted(workshop, data, nameof(Reins));
    }

    /// <summary>
    /// A standalone model uses one atlas and one draw for all its meshes.
    /// </summary>
    static Surface[] Textured(List<float> data, string name, Vector3 offset, float scale, int finish, out RgbaImage atlas)
    {
        int first = data.Count / 6;
        var model = new GlbReader(Path.Combine(Folder, name + ".glb"));
        atlas = model.AppendTextured(data, Matrix4x4.CreateTranslation(offset) * Matrix4x4.CreateScale(scale));

        return [new Surface(first, data.Count / 6 - first, new Vector4(Vector3.One, finish))];
    }

    /// <summary>
    /// Convert linear glTF factors to the marker shader's display space and select the workshop finish.
    /// </summary>
    static Surface[] Painted(GlbReader workshop, List<float> data, string name)
    {
        var surfaces = new List<Surface>();
        foreach (var (material, colour, first, count) in workshop.AppendPainted(data, name))
        {
            int finish = material switch
            {
                "Cherry" or "Candle" or "Mint" or "Blue" or "Rose" => 4,
                "Fleece" when name == nameof(Snowman) => -1,
                "Brass" or "Pewter" => 1,
                "Walnut" => 2,
                _ when name == nameof(Present) => 3,
                _ => 0,
            };
            var paint = new Vector4(Display(colour.X), Display(colour.Y), Display(colour.Z), finish);
            surfaces.Add(new Surface(first, count, paint));
        }

        return [.. surfaces];
    }

    /// <summary>
    /// Workshop paint uses 8-bit channels with gamma 2.2.
    /// </summary>
    static float Display(float value) => MathF.Round(MathF.Pow(value, 1 / 2.2f) * 255) / 255;

    /// <summary>
    /// Encode the marker shader's RGB24 normal as an exact float.
    /// </summary>
    internal static int PackedNormal(Vector3 n)
    {
        static int Pack(float value) => (int)MathF.Round((value + 1) * 127.5f);

        return Pack(n.X) | Pack(n.Y) << 8 | Pack(n.Z) << 16;
    }
}
