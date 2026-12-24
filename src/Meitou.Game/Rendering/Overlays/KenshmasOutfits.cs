using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using static Meitou.Simulation.ChristmasState;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Client-only skinned armour. No item or material is registered in the world database.
/// </summary>
sealed class KenshmasOutfits
{
    /// <summary>
    /// Absolute paths let the regular character loaders read the build's assets from any working directory.
    /// </summary>
    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Kenshmas");

    /// <summary>
    /// Each shared mesh pair has a single clothing material for both rigs.
    /// </summary>
    static readonly Dictionary<int, (GameRecord Item, GameRecord Material)> Pieces = new()
    {
        [Hats] = Piece("hat", AttachSlot.Hat, hideHair: true),
        [Jacket] = Piece("gi", AttachSlot.Body, 0x187),
        [Trousers] = Piece("pants", AttachSlot.Legs, 0x210),
    };

    /// <summary>
    /// Share a derived look across frames and characters with the same base appearance and choices.
    /// </summary>
    readonly ConditionalWeakTable<CharacterAppearance, Dictionary<int, CharacterAppearance>> _looks = new();

    /// <summary>
    /// Leave all gameplay stats, equipment and permanent appearance data on the original character.
    /// </summary>
    internal CharacterAppearance Dress(CharacterAppearance look, ChristmasState state, CharacterId id, GameDatabase? db, int visible)
    {
        int mask = 0;
        foreach (int bit in Pieces.Keys)
            if (state.Wears(id, bit)) mask |= bit;

        if (state.Wears(id, Beards)) mask |= Beards;
        if (state.Wears(id, Belly)) mask |= Belly;
        mask &= visible;
        if (mask == 0) return look;

        var variants = _looks.GetOrCreateValue(look);
        if (variants.TryGetValue(mask, out var cached)) return cached;

        return variants[mask] = Apply(look, db, mask);
    }

    /// <summary>
    /// The title wanderer's hat replaces any saved headgear on a derived appearance.
    /// </summary>
    internal static CharacterAppearance SantaHat(CharacterAppearance look) => look.WithCostume([Pieces[Hats]], null);

    /// <summary>
    /// The title hunters wear the Santa jacket and a white beard over their individual looks.
    /// </summary>
    internal static CharacterAppearance HunterSuit(CharacterAppearance look, GameDatabase db) => Apply(look, db, Jacket | Beards);

    /// <summary>
    /// Build a costume from the selected pieces without changing the combat loadout.
    /// </summary>
    static CharacterAppearance Apply(CharacterAppearance look, GameDatabase? db, int mask)
    {
        var worn = Pieces
            .Where(p => (mask & p.Key) != 0)
            .Select(p => p.Value)
            .ToList();
        string? partMap = null;
        if ((mask & Clothing) != 0) partMap = Path.Combine(Folder, look.Female ? "kenshmas_female.png" : "kenshmas_male.png");

        var dressed = look.WithCostume(worn, partMap);
        if ((mask & Beards) != 0 && db?.Find("59450-Ark Haircuts.mod") is { } beard) dressed = dressed.WithBeard(beard, Vector3.One);
        if ((mask & Belly) != 0) dressed = dressed.WithBulges([.. dressed.Bulges, ChristmasModels.BellyShape]);

        return dressed;
    }

    /// <summary>
    /// Seat the title Thralls' caps on their bare necks. The hat meshes have their brims at about Y 18.3 in the human binding pose.
    /// </summary>
    internal static CharacterAppearance ThrallHat(CharacterAppearance look)
    {
        var dressed = SantaHat(look);
        int index = dressed.Parts.FindIndex(p => p.Slot == AttachSlot.Hat);
        if (index < 0) return dressed;

        var pose = Matrix4x4.CreateScale(1.65f, new Vector3(0, 18.3f, 0)) * Matrix4x4.CreateTranslation(0, -2.35f, 0);
        dressed.Parts[index] = dressed.Parts[index] with { Mode = AttachMode.Bone, BindPose = ("Bip01 Neck", pose) };

        return dressed;
    }

    /// <summary>
    /// Supply just the fields the shared armour and clothing material loaders consume.
    /// </summary>
    static (GameRecord, GameRecord) Piece(string name, AttachSlot slot, int hide = 0, bool hideHair = false)
    {
        string id = "kenshmas_" + name;
        string path = Path.Combine(Folder, id);
        var item = new FcsRecord { StringId = id, Name = id, RecordType = FcsRecordType.Armour };
        item.Ints["slot"] = (int)slot;
        item.Ints["hide parts"] = hide;
        item.Bools["hide hair"] = hideHair;
        item.Filenames["mesh"] = path + "_male.mesh";
        item.Filenames["mesh female"] = path + "_female.mesh";

        var texture = new FcsRecord { StringId = id + "_material", Name = id, RecordType = FcsRecordType.MaterialSpecsClothing };
        texture.Filenames["texture map"] = path + "_d.dds";
        texture.Filenames["normal map"] = path + "_n.dds";

        return (GameRecord.Local(item, ""), GameRecord.Local(texture, ""));
    }
}
