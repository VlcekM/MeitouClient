namespace Meitou.Data.Textures;

/// <summary>
/// Which texture category a quality level applies to: objects (buildings and foliage), characters, or terrain.
/// </summary>
public enum TextureCategory
{
    /// <summary>
    /// Building, prop, and foliage textures.
    /// </summary>
    Object,

    /// <summary>
    /// Character body, hair, armour, and weapon textures.
    /// </summary>
    Character,

    /// <summary>
    /// Terrain biome layer textures.
    /// </summary>
    Terrain,
}

/// <summary>
/// The game's <c>texture resolution gimping</c> setting (docs/formats/settings.md, "Graphics: textures"): how many top mip
/// levels of block-compressed DDS textures are dropped as they are loaded, and the texture memory budget that goes with it.
/// Each <see cref="TextureCategory"/> has its own level (object/foliage and character caches reload live; terrain layer arrays
/// are sized once at start).
/// </summary>
public static class TextureQuality
{
    /// <summary>
    /// The value when the key is missing (High).
    /// </summary>
    public const int Default = 1;
    /// <summary>
    /// The highest level, Fugly.
    /// </summary>
    public const int Maximum = 4;

    /// <summary>
    /// The character texture quality level (0 Maximum, 1 High, 2 Medium, 3 Low, 4 Fugly).
    /// </summary>
    public static int CharacterLevel { get; set; }

    /// <summary>
    /// The terrain texture quality level (0 Maximum, 1 High, 2 Medium, 3 Low, 4 Fugly).
    /// </summary>
    public static int TerrainLevel { get; set; }

    /// <summary>
    /// The object and foliage texture quality level (0 Maximum, 1 High, 2 Medium, 3 Low, 4 Fugly).
    /// </summary>
    public static int ObjectLevel { get; set; }

    /// <summary>
    /// The level (0 Maximum, 1 High, 2 Medium, 3 Low, 4 Fugly). Getting returns <see cref="ObjectLevel"/>; setting sets all three
    /// categories. The tools and tests that do not set it keep 0: nothing dropped.
    /// </summary>
    public static int Level
    {
        get => ObjectLevel;
        set => CharacterLevel = TerrainLevel = ObjectLevel = value;
    }

    /// <summary>
    /// The current quality level for <paramref name="category"/>.
    /// </summary>
    public static int LevelOf(TextureCategory category) => category switch
    {
        TextureCategory.Character => CharacterLevel,
        TextureCategory.Terrain => TerrainLevel,
        _ => ObjectLevel,
    };

    /// <summary>
    /// The options' labels, indexed by level.
    /// </summary>
    public static readonly string[] Labels = ["Maximum", "High", "Medium", "Low", "Fugly"];

    /// <summary>
    /// Mip levels dropped from a texture called <paramref name="name"/> in resource group <paramref name="group"/> at <paramref name="level"/>
    /// (the game's resource-loading listener, FUN_14082ddc0): none for names without <c>dds</c> or in the groups <c>Overlaymaps</c>,
    /// <c>GUI</c>, <c>PLSM2</c> or an empty group; otherwise the level, one fewer for <c>_LO.</c>, and, while still above 0, one fewer for
    /// a name without <c>_HI.</c> outside the group <c>Landscape</c>. Never below 0 (the exe's handling of a negative count is not traced:
    /// at Maximum nothing is touched).
    /// </summary>
    public static int LevelsToDrop(string name, string group, int level)
    {
        if (level <= 0) return 0;
        if (group.Length == 0 || group is "Overlaymaps" or "GUI" or "PLSM2") return 0;
        if (!name.Contains("dds", StringComparison.OrdinalIgnoreCase)) return 0;
        int n = level;
        if (name.Contains("_LO.", StringComparison.Ordinal)) n--;
        if (n > 0 && !name.Contains("_HI.", StringComparison.Ordinal) && group != "Landscape") n--;
        return Math.Max(n, 0);
    }

    /// <summary>
    /// <see cref="LevelsToDrop(string, string, int)"/> at the current level of <paramref name="category"/>.
    /// </summary>
    public static int LevelsToDrop(string name, string group, TextureCategory category) => LevelsToDrop(name, group, LevelOf(category));

    /// <summary>
    /// <see cref="LevelsToDrop(string, string, int)"/> at the current <see cref="Level"/>.
    /// </summary>
    public static int LevelsToDrop(string name, string group) => LevelsToDrop(name, group, Level);

    /// <summary>
    /// The TextureManager's memory budget in MiB (FUN_140816d90): 2 GiB at Maximum, 1.5 GiB at High, 1 GiB below. (The game sets it on
    /// the one manager; the viewer's texture caches each apply it to themselves.)
    /// </summary>
    public static int MemoryBudgetMb(int level) => level switch { 0 => 2048, 1 => 1536, _ => 1024 };

    /// <summary>
    /// The file after the game's in-memory DDS rewrite (FUN_14082d840): <paramref name="levels"/> top mip levels removed from a DXT
    /// texture (FourCC <c>DXT*</c>; <c>DX10</c> headers, ATI1/ATI2, uncompressed, cube maps and volumes are left alone). It stops early
    /// when, before a drop, fewer than 2 mips remain or a side is already below 5. The surfaces are re-sliced, not copied.
    /// </summary>
    public static DdsFile DropTopMips(DdsFile dds, int levels) => AppliesTo(dds) ? StreamedMips(dds, levels) : dds;

    /// <summary>
    /// Whether the original game's texture quality setting applies to this file.
    /// </summary>
    public static bool AppliesTo(DdsFile dds) => dds.IsSingleImage2D && dds.DxgiFormat is null
        && dds.FourCc?.StartsWith("DXT", StringComparison.Ordinal) == true;

    /// <summary>
    /// Whether mip streaming can replace this image with a smaller one and later restore its original top level.
    /// </summary>
    public static bool CanStream(DdsFile dds) => StreamedDrop(dds, 1) != 0;

    /// <summary>
    /// The actual top levels skipped for a streaming request. Keep the game's DXT limit. For other formats only stream complete chains,
    /// since the GPU generates all lower levels of an incomplete chain from its top image.
    /// </summary>
    public static int StreamedDrop(DdsFile dds, int levels)
    {
        if (AppliesTo(dds)) return dds.DropCount(levels, 5);

        return dds.HasFullMipChain ? dds.DropCount(levels, 2) : 0;
    }

    /// <summary>
    /// The image with the requested levels skipped. Callers include the quality setting only where <see cref="AppliesTo"/> allows it.
    /// </summary>
    public static DdsFile StreamedMips(DdsFile dds, int levels) => dds.SliceMips(StreamedDrop(dds, levels));
}