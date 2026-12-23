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
        [Wreath] = Piece("rattan", AttachSlot.Hat),
        [Tengu] = Piece("tengu", AttachSlot.Hat),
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
    internal CharacterAppearance Dress(CharacterAppearance look, ChristmasState state, CharacterId id, GameDatabase? db)
    {
        int mask = 0;
        foreach (int bit in Pieces.Keys)
            if (state.Wears(id, bit)) mask |= bit;

        if (state.Wears(id, Beards)) mask |= Beards;
        if (state.Wears(id, Belly)) mask |= Belly;
        if (mask == 0) return look;

        var variants = _looks.GetOrCreateValue(look);
        if (variants.TryGetValue(mask, out var cached)) return cached;

        var worn = Pieces.Where(p => (mask & p.Key) != 0).Select(p => p.Value).ToList();
        string? partMap = null;
        if ((mask & Clothing) != 0) partMap = Path.Combine(Folder, look.Female ? "kenshmas_female.png" : "kenshmas_male.png");

        var dressed = look.WithCostume(worn, partMap);
        if ((mask & Beards) != 0 && db?.Find("59450-Ark Haircuts.mod") is { } beard) dressed = dressed.WithBeard(beard, Vector3.One);
        if ((mask & Belly) != 0) dressed = dressed.WithBulges([.. dressed.Bulges, ChristmasModels.BellyShape]);

        return variants[mask] = dressed;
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
