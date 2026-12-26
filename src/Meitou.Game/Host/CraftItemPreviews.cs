using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// Connects the Crafting Details output to the dropped-item renderer and a hidden, front-facing armour mannequin.
/// </summary>
sealed class CraftItemPreviews(GameHost host)
{
    /// <summary>
    /// Draw key bit separating crafting mannequin instances from live characters and other preview systems.
    /// </summary>
    const long MannequinKeyBit = 1L << 50;

    /// <summary>
    /// Pending or built mannequin preview for one armour item key.
    /// </summary>
    sealed record Mannequin(IconKey Item, long Key, (float Centre, float Height) Framing, Task<CharacterAppearance?> Look);

    /// <summary>
    /// Game database the cached mannequin was built from.
    /// </summary>
    GameDatabase? _db;

    /// <summary>
    /// Current armour mannequin request, if any.
    /// </summary>
    Mannequin? _mannequin;

    /// <summary>
    /// Whether the current frame wants the armour mannequin rendered into the portrait atlas.
    /// </summary>
    bool _showArmour;

    /// <summary>
    /// Monotonic counter keeping each mannequin's draw key unique.
    /// </summary>
    uint _serial;

    /// <summary>
    /// Shows the currently inspected item, or releases the mannequin when the details panel closes.
    /// </summary>
    public CraftPreviewImage? Show(InventoryItemView? item)
    {
        _showArmour = false;
        if (!ReferenceEquals(_db, host.Scene.Database))
        {
            _mannequin = null;
            _db = host.Scene.Database;
        }

        if (item is null || _db?.Find(item.Record) is not { } record) return null;

        return record.Type == FcsRecordType.Armour ? ShowArmour(record, item) : ShowGroundItem(record, item.Material);
    }

    /// <summary>
    /// Adds the mannequin and its own atlas request through the normal portrait render pass.
    /// </summary>
    public void AddRequest(CharacterRenderer characters)
    {
        if (_showArmour && _mannequin is { } preview)
            characters.PortraitRequests.Add(new PortraitRequest(preview.Key, CharacterRenderer.CraftPreviewCell, 0)
                { BodyFraming = preview.Framing });
    }

    /// <summary>
    /// Lists the mannequin as a preview-only instance so it is posed for the atlas and invisible in the world.
    /// </summary>
    public void AddInstance(CharacterDrawList list, Vector3 eye)
    {
        if (_showArmour && _mannequin is { Look.IsCompletedSuccessfully: true, Look.Result: { } look } preview)
            list.Add(new CharacterInstance(preview.Key, look, eye, 0f, []) { Hidden = true });
    }

    /// <summary>
    /// Shows the inventory record's actual worn meshes on a compatible body.
    /// </summary>
    CraftPreviewImage? ShowArmour(GameRecord record, InventoryItemView item)
    {
        _showArmour = true;
        var key = new IconKey(item.Record, item.Material, item.Colour);
        if (_mannequin?.Item != key)
        {
            var db = _db!;
            var clothing = new LoadoutItem(record)
            {
                Material = db.Find(item.Material),
                Colour = db.Find(item.Colour),
            };
            string root = host.Install.Root;
            _mannequin = new(key, MannequinKeyBit | ++_serial, FramingOf(record),
                Task.Run(() => BuildMannequin(db, root, clothing)));
        }

        if (host.ActiveCharacters is not { } characters || !characters.HasCraftPreview(_mannequin.Key)) return null;

        var (atlas, sampled) = characters.PortraitAtlas;
        int cell = CharacterRenderer.CraftPreviewCell;
        int pitch = CharacterRenderer.PortraitCell;
        int size = CharacterRenderer.PortraitSizeFor(characters.Look);
        float x = cell % CharacterRenderer.PortraitColumns * pitch;
        float y = cell / CharacterRenderer.PortraitColumns * pitch;
        return new(sampled, size, size, new Vector4(x / atlas.Desc.Width, y / atlas.Desc.Height,
            (x + size) / atlas.Desc.Width, (y + size) / atlas.Desc.Height));
    }

    /// <summary>
    /// Builds a mannequin without a character's normal outfit. Falls back to another playable body when the item has a race-specific mesh.
    /// </summary>
    static CharacterAppearance? BuildMannequin(GameDatabase db, string root, LoadoutItem clothing)
    {
        var human = db.Find("17-gamedata.quack");
        var (only, never) = RaceLimiter.Of(clothing.Record);
        var races = db.OfType(FcsRecordType.Race).Where(race => race.GetBool("playable") || only.Contains(race.StringId));
        if (human is not null) races = races.Prepend(human).Distinct();

        foreach (var race in races)
        {
            if (!RaceLimiter.Allows(only, never, race.StringId, item: clothing.Record.StringId)) continue;

            try
            {
                bool female = clothing.Record.GetPath("mesh").Length == 0 && clothing.Record.GetPath("mesh female").Length > 0;
                var loadout = CharacterGenerator.Generate(db, root, race, 1, female: female);
                loadout.Clothing.Clear();
                loadout.Clothing.Add(clothing);
                var look = CharacterAppearance.Build(db, root, race.StringId, new CharacterOptions { Loadout = loadout, Shaved = true });
                if (look.Parts.Any(part => part.Record == clothing.Record)) return look;
            }
            catch (Exception e) when (e is IOException or FcsFormatException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
            {
                // Some playable mod races are missing their character assets. Try the next body.
            }
        }

        return null;
    }

    /// <summary>
    /// Frames the part of the front-facing body that wears this armour.
    /// </summary>
    static (float Centre, float Height) FramingOf(GameRecord record) => (AttachSlot)record.GetInt("slot", (int)AttachSlot.Body) switch
    {
        AttachSlot.Hat or AttachSlot.Eyes or AttachSlot.Neck => (0.87f, 0.38f),
        AttachSlot.Legs => (0.33f, 0.75f),
        AttachSlot.Boots => (0.19f, 0.48f),
        AttachSlot.Belt => (0.51f, 0.53f),
        _ => (0.63f, 0.83f),
    };

    /// <summary>
    /// Uses the same placed mesh and model material as a loose item, in a repeatable pose on level ground.
    /// </summary>
    CraftPreviewImage? ShowGroundItem(GameRecord item, string material)
    {
        if (host.ActiveObjects is not { } objects) return null;

        var rotation = item.Type switch
        {
            FcsRecordType.Weapon => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI),
            FcsRecordType.Container => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI * 0.5f),
            _ => Quaternion.Identity,
        };
        var spec = _db?.Find(material) is { Type: FcsRecordType.MaterialSpecsWeapon } model ? model : null;
        if (WorldObjectLayout.Item(item, item.StringId, Vector3.Zero, rotation, material: spec) is not { } placed
            || !objects.TryGetGroundItemPreview(item.StringId, material, placed, out var preview)) return null;

        return new(preview.Sampled, preview.Texture.Desc.Width, preview.Texture.Desc.Height, new Vector4(0f, 0f, 1f, 1f));
    }
}
